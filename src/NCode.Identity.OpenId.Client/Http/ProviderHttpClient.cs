// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Identity.OpenId.Client.Options;
using NCode.Jose.DPoP.Http.Protocol;

namespace NCode.Identity.OpenId.Client.Http;

/// <summary>
/// Sends requests to an OpenID provider with a timeout and a response size cap. It streams each response body into
/// pooled memory that is zeroed when released, because a body may carry tokens. A call throws an
/// <see cref="OpenIdProviderException"/> when the provider cannot be reached, does not answer in time or breaks off its
/// answer, and when the body is too large, or is not the valid JSON or UTF-8 that its media type declares.
/// </summary>
internal class ProviderHttpClient(
    IHttpClientFactory httpClientFactory,
    IOptions<OpenIdClientOptions> options
)
{
    private IHttpClientFactory HttpClientFactory { get; } = httpClientFactory;

    private OpenIdClientOptions Options { get; } = options.Value;

    public virtual ValueTask<ProviderHttpResponse> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    ) => SendAsync(request, OpenIdClientDefaults.HttpClientName, cancellationToken);

    public virtual async ValueTask<ProviderHttpResponse> SendAsync(
        HttpRequestMessage request,
        string httpClientName,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var isUpstream = ProviderTransports.IsUpstreamHttpClient(httpClientName);
        var totalTimeout = isUpstream ? Options.Upstream.TotalTimeout : Options.TotalTimeout;
        var address = Describe(request.RequestUri);
        var maxResponseSizeBytes = isUpstream
            ? Options.Upstream.MaxResponseSizeBytes
            : Options.MaxResponseSizeBytes;

        // The sink refuses an upstream request that is not https whatever the resolvers checked, so no caller reaches a
        // provider over http.
        if (isUpstream && request.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new OpenIdProviderException(
                $"The upstream request to '{address}' is not an https URL."
            );

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken
        );
        timeoutSource.CancelAfter(totalTimeout);
        var token = timeoutSource.Token;

        try
        {
            var client = HttpClientFactory.CreateClient(httpClientName);

            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                token
            );

            using var body = BufferFactory.CreateContiguousBufferWriter(isSensitive: true);
            var withinLimit = await TryReadBodyAsync(
                response.Content,
                body,
                maxResponseSizeBytes,
                token
            );
            if (!withinLimit)
                throw new OpenIdProviderException(
                    $"The response from '{address}' is larger than {maxResponseSizeBytes} bytes."
                );

            var content = body.WrittenMemory;

            // A DPoP-Nonce header that holds no nonce, or more than one, is ignored.
            DPoPNonceHeader.TryRead(response, out var dpopNonce);
            var isNonceChallenge = UseNonceChallenge.IsInChallenge(response);

            var wwwAuthenticate =
                response.Headers.WwwAuthenticate.Count > 0
                    ? response.Headers.WwwAuthenticate.ToString()
                    : null;
            var mediaType = response.Content.Headers.ContentType?.MediaType;

            if (content.IsEmpty)
                return new ProviderHttpResponse((int)response.StatusCode, null)
                {
                    DPoPNonce = dpopNonce,
                    IsNonceChallenge = isNonceChallenge,
                    MediaType = mediaType,
                    WwwAuthenticate = wwwAuthenticate,
                };

            if (
                string.Equals(
                    mediaType,
                    OpenIdProtocol.MediaTypes.Jwt,
                    StringComparison.OrdinalIgnoreCase
                )
            )
                return new ProviderHttpResponse((int)response.StatusCode, null)
                {
                    DPoPNonce = dpopNonce,
                    IsNonceChallenge = isNonceChallenge,
                    MediaType = mediaType,
                    WwwAuthenticate = wwwAuthenticate,
                    Jwt = SecureEncoding.UTF8.GetString(content.Span).Trim(),
                };

            if (
                !string.Equals(
                    mediaType,
                    OpenIdProtocol.MediaTypes.Json,
                    StringComparison.OrdinalIgnoreCase
                )
                && !string.Equals(
                    mediaType,
                    OpenIdProtocol.MediaTypes.JwkSet,
                    StringComparison.OrdinalIgnoreCase
                )
            )
                return new ProviderHttpResponse((int)response.StatusCode, null)
                {
                    DPoPNonce = dpopNonce,
                    IsNonceChallenge = isNonceChallenge,
                    MediaType = mediaType,
                    WwwAuthenticate = wwwAuthenticate,
                };

            var jsonElement = JsonElement.Parse(content.Span);
            return new ProviderHttpResponse((int)response.StatusCode, jsonElement)
            {
                DPoPNonce = dpopNonce,
                IsNonceChallenge = isNonceChallenge,
                MediaType = mediaType,
                WwwAuthenticate = wwwAuthenticate,
            };
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new OpenIdProviderException($"The request to '{address}' timed out.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new OpenIdProviderException(
                $"The OpenID provider at '{address}' could not be reached.",
                exception
            );
        }
        // The body is read once the response headers are in, so HttpClient does not wrap the failure of a connection
        // that breaks off after them in an HttpRequestException.
        catch (IOException exception)
        {
            throw new OpenIdProviderException(
                $"The response from '{address}' broke off before it was complete.",
                exception
            );
        }
        // A body in a content encoding that the handler decompresses fails with an InvalidDataException while it is
        // read when its compressed data is corrupt.
        catch (InvalidDataException exception)
        {
            throw new OpenIdProviderException(
                $"The response from '{address}' could not be decompressed.",
                exception
            );
        }
        catch (JsonException exception)
        {
            throw new OpenIdProviderException(
                $"The response from '{address}' is not valid JSON.",
                exception
            );
        }
        catch (DecoderFallbackException exception)
        {
            throw new OpenIdProviderException(
                $"The response from '{address}' is not valid UTF-8.",
                exception
            );
        }
    }

    /// <summary>
    /// Describes a request address for a message without its query string or fragment, which can carry secrets.
    /// </summary>
    /// <param name="uri">The address of the request.</param>
    /// <returns>The scheme, authority and path of an absolute address; otherwise a generic description.</returns>
    private static string Describe(Uri? uri)
    {
        return uri is { IsAbsoluteUri: true }
            ? uri.GetLeftPart(UriPartial.Path)
            : "a relative address";
    }

    /// <summary>
    /// Streams the response body into <paramref name="destination"/> while enforcing
    /// <see cref="OpenIdClientOptions.MaxResponseSizeBytes"/> or the transport's own bound: the declared
    /// <c>Content-Length</c> is checked first, and the running total is checked again before each chunk is committed.
    /// </summary>
    /// <param name="content">The response content to read.</param>
    /// <param name="destination">The writer that receives the body's bytes.</param>
    /// <param name="maxResponseSizeBytes">The size limit of the body.</param>
    /// <param name="cancellationToken">A token to observe while waiting for the body.</param>
    /// <returns><c>true</c> when the whole body was read; <c>false</c> when it exceeds the size limit.</returns>
    private static async ValueTask<bool> TryReadBodyAsync(
        HttpContent content,
        ContiguousBufferWriter<byte> destination,
        int maxResponseSizeBytes,
        CancellationToken cancellationToken
    )
    {
        if (content.Headers.ContentLength > maxResponseSizeBytes)
            return false;

        await using var stream = await content.ReadAsStreamAsync(cancellationToken);

        var total = 0;
        while (true)
        {
            var memory = destination.GetMemory(sizeHint: 0);
            var read = await stream.ReadAsync(memory, cancellationToken);
            if (read == 0)
                return true;

            // Enforce the cap before committing the chunk, so overflow bytes are never exposed to the caller.
            if (total + read > maxResponseSizeBytes)
                return false;

            total += read;
            destination.Advance(read);
        }
    }
}
