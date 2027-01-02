// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Identity.OpenId.Client.Caching;
using NCode.Identity.OpenId.Client.Http;
using NCode.Identity.OpenId.Client.Logging;
using NCode.Identity.OpenId.Client.Options;

namespace NCode.Identity.OpenId.Client.Discovery;

/// <summary>
/// Provides a default implementation of <see cref="IProviderMetadataResolver"/> that fetches, validates and caches the
/// discovery document of an authority.
/// </summary>
internal class DefaultProviderMetadataResolver(
    ILogger<DefaultProviderMetadataResolver> logger,
    TimeProvider timeProvider,
    IOptions<OpenIdClientOptions> options,
    ProviderHttpClient providerHttpClient
) : IProviderMetadataResolver
{
    private ILogger<DefaultProviderMetadataResolver> Logger { get; } = logger;

    private OpenIdClientOptions Options { get; } = options.Value;

    private ProviderHttpClient ProviderHttpClient { get; } = providerHttpClient;

    private RefreshingCache<OpenIdProviderMetadata> Cache { get; } = new(timeProvider);

    /// <inheritdoc />
    public async ValueTask<OpenIdProviderMetadata> GetMetadataAsync(
        string authority,
        string transport,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(transport);

        ProviderTransports.ThrowIfUnknown(transport, nameof(transport));

        var isUpstream = ProviderTransports.IsUpstream(transport);
        if (!IsAcceptable(authority, isUpstream) || authority.Contains('?'))
            throw new ArgumentException(
                isUpstream
                    ? "The authority must be an absolute https URL without a query."
                    : "The authority must be an absolute https URL (or http on a loopback host) without a query.",
                nameof(authority)
            );

        var policy = RefreshingCachePolicy.Create(Options, transport);
        var key = ProviderTransports.CreateCacheKey(transport, authority);

        return await Cache.GetAsync(
            key,
            policy,
            token => FetchAsync(authority, transport, isUpstream, token),
            cancellationToken
        );
    }

    /// <summary>
    /// Determines whether a value is an endpoint URL the client accepts: an absolute <c>https</c> URL, or also
    /// <c>http</c> on a loopback host, except that the upstream transport accepts <c>https</c> alone.
    /// </summary>
    /// <param name="value">The value to check.</param>
    /// <param name="isUpstream">Whether the value is read over the upstream transport.</param>
    /// <returns><see langword="true"/> when the client accepts the value; otherwise, <see langword="false"/>.</returns>
    private static bool IsAcceptable(string? value, bool isUpstream) =>
        ProviderUri.TryParseEndpoint(value, out var uri)
        && (!isUpstream || uri.Scheme == Uri.UriSchemeHttps);

    private async ValueTask<OpenIdProviderMetadata> FetchAsync(
        string authority,
        string transport,
        bool isUpstream,
        CancellationToken cancellationToken
    )
    {
        var requestUri = authority.TrimEnd('/') + OpenIdProtocol.WellKnownPaths.OpenIdConfiguration;
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        var acceptHeader = new MediaTypeWithQualityHeaderValue(OpenIdProtocol.MediaTypes.Json);
        request.Headers.Accept.Add(acceptHeader);

        var httpClientName = ProviderTransports.GetHttpClientName(transport);

        ProviderHttpResponse response;
        try
        {
            response = await ProviderHttpClient.SendAsync(
                request,
                httpClientName,
                cancellationToken
            );
        }
        catch (OpenIdProviderException exception)
        {
            Logger.ProviderMetadataFetchFailed(authority, exception.Message, exception);
            throw;
        }

        if (response.StatusCode != ProviderStatusCodes.Status200OK)
            throw Fail(authority, $"The discovery endpoint returned status {response.StatusCode}.");

        if (response.Json is not { ValueKind: JsonValueKind.Object } json)
            throw Fail(authority, "The discovery endpoint did not return a JSON object.");

        OpenIdProviderMetadata? metadata;
        try
        {
            // A JSON object never deserializes to null, so the null case is a defensive guard only.
            metadata =
                json.Deserialize<OpenIdProviderMetadata>()
                ?? throw Fail(authority, "The response is not a valid discovery document.");
        }
        catch (JsonException exception)
        {
            throw Fail(authority, "The response is not a valid discovery document.", exception);
        }

        if (!string.Equals(metadata.Issuer, authority, StringComparison.Ordinal))
            throw Fail(
                authority,
                "The issuer of the discovery document does not match the authority."
            );

        if (string.IsNullOrEmpty(metadata.TokenEndpoint) || string.IsNullOrEmpty(metadata.JwksUri))
            throw Fail(
                authority,
                "The discovery document lacks the token_endpoint or the jwks_uri."
            );

        foreach (
            var (name, value) in new (string, string?)[]
            {
                (
                    OpenIdProtocol.MetadataNames.AuthorizationEndpoint,
                    metadata.AuthorizationEndpoint
                ),
                (OpenIdProtocol.MetadataNames.TokenEndpoint, metadata.TokenEndpoint),
                (OpenIdProtocol.MetadataNames.UserInfoEndpoint, metadata.UserInfoEndpoint),
                (OpenIdProtocol.MetadataNames.JwksUri, metadata.JwksUri),
                (OpenIdProtocol.MetadataNames.EndSessionEndpoint, metadata.EndSessionEndpoint),
                (OpenIdProtocol.MetadataNames.RevocationEndpoint, metadata.RevocationEndpoint),
                (
                    OpenIdProtocol.MetadataNames.PushedAuthorizationRequestEndpoint,
                    metadata.PushedAuthorizationRequestEndpoint
                ),
            }
        )
        {
            if (value is not null && !IsAcceptable(value, isUpstream))
                throw Fail(
                    authority,
                    $"The {name} of the discovery document is not an https URL (or http on a loopback host)."
                );
        }

        if (metadata.MtlsEndpointAliases is not null)
        {
            foreach (var (name, value) in metadata.MtlsEndpointAliases)
            {
                if (!IsAcceptable(value, isUpstream))
                    throw Fail(
                        authority,
                        $"The {OpenIdProtocol.MetadataNames.MtlsEndpointAliases} entry '{name}' of the discovery document is not an https URL (or http on a loopback host)."
                    );
            }
        }

        return metadata;
    }

    private OpenIdProviderException Fail(
        string authority,
        string reason,
        Exception? innerException = null
    )
    {
        Logger.ProviderMetadataFetchFailed(authority, reason, innerException);
        return innerException is null
            ? new OpenIdProviderException(reason)
            : new OpenIdProviderException(reason, innerException);
    }
}
