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
using NCode.Secrets.Collections;

namespace NCode.Identity.OpenId.Client.Keys;

/// <summary>
/// Provides a default implementation of <see cref="IProviderKeySetResolver"/> that fetches, imports and caches the JSON
/// Web Key Set published at the <c>jwks_uri</c> of an authority.
/// </summary>
internal class DefaultProviderKeySetResolver(
    ILogger<DefaultProviderKeySetResolver> logger,
    TimeProvider timeProvider,
    IOptions<OpenIdClientOptions> options,
    ProviderHttpClient providerHttpClient,
    IProviderMetadataResolver metadataResolver,
    ProviderKeySetImporter importer,
    ISecretKeyCollectionFactory secretKeyCollectionFactory
) : IProviderKeySetResolver
{
    private ILogger<DefaultProviderKeySetResolver> Logger { get; } = logger;

    private OpenIdClientOptions Options { get; } = options.Value;

    private ProviderHttpClient ProviderHttpClient { get; } = providerHttpClient;

    private IProviderMetadataResolver MetadataResolver { get; } = metadataResolver;

    private ProviderKeySetImporter Importer { get; } = importer;

    private ISecretKeyCollectionFactory SecretKeyCollectionFactory { get; } =
        secretKeyCollectionFactory;

    private RefreshingCache<ISecretKeyCollection> Cache { get; } = new(timeProvider);

    /// <inheritdoc />
    public async ValueTask<ISecretKeyCollection> GetSigningKeysAsync(
        string authority,
        string transport,
        CancellationToken cancellationToken
    )
    {
        var jwksUri = await GetJwksUriAsync(authority, transport, cancellationToken);

        var policy = RefreshingCachePolicy.Create(Options, transport);
        var key = transport + "\n" + jwksUri;
        return await Cache.GetAsync(
            key,
            policy,
            token => FetchAsync(jwksUri, transport, token),
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async ValueTask<ISecretKeyCollection> RefreshSigningKeysAsync(
        string authority,
        string transport,
        CancellationToken cancellationToken
    )
    {
        var jwksUri = await GetJwksUriAsync(authority, transport, cancellationToken);

        var policy = RefreshingCachePolicy.Create(Options, transport);
        var key = transport + "\n" + jwksUri;
        return await Cache.RefreshAsync(
            key,
            policy,
            token => FetchAsync(jwksUri, transport, token),
            cancellationToken
        );
    }

    private async ValueTask<string> GetJwksUriAsync(
        string authority,
        string transport,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(transport);

        if (!OpenIdClientTransports.IsKnown(transport))
            throw new ArgumentException("The transport is not known.", nameof(transport));

        var metadata = await MetadataResolver.GetMetadataAsync(
            authority,
            transport,
            cancellationToken
        );
        return metadata.JwksUri
            ?? throw new OpenIdProviderException(
                "The discovery document of the provider lacks the jwks_uri."
            );
    }

    private async ValueTask<ISecretKeyCollection> FetchAsync(
        string jwksUri,
        string transport,
        CancellationToken cancellationToken
    )
    {
        var isUpstream = string.Equals(
            transport,
            OpenIdClientTransports.Upstream,
            StringComparison.Ordinal
        );

        if (!ProviderUri.TryParseEndpoint(jwksUri, out var uri))
            throw Fail(jwksUri, "The jwks_uri is not an https URL (or http on a loopback host).");

        if (isUpstream && uri.Scheme != Uri.UriSchemeHttps)
            throw Fail(jwksUri, "The jwks_uri is not an https URL.");

        using var request = new HttpRequestMessage(HttpMethod.Get, jwksUri);
        var jwkSetAccept = new MediaTypeWithQualityHeaderValue(OpenIdProtocol.MediaTypes.JwkSet);
        request.Headers.Accept.Add(jwkSetAccept);
        var jsonAccept = new MediaTypeWithQualityHeaderValue(OpenIdProtocol.MediaTypes.Json);
        request.Headers.Accept.Add(jsonAccept);

        var httpClientName = isUpstream
            ? OpenIdClientDefaults.UpstreamHttpClientName
            : OpenIdClientDefaults.HttpClientName;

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
            Logger.ProviderKeySetFetchFailed(jwksUri, exception.Message, exception);
            throw;
        }

        if (response.StatusCode != ProviderStatusCodes.Status200OK)
            throw Fail(jwksUri, $"The jwks_uri returned status {response.StatusCode}.");

        if (response.Json is not { ValueKind: JsonValueKind.Object } json)
            throw Fail(jwksUri, "The jwks_uri did not return a JSON object.");

        if (!Importer.TryImport(json, out var keys, out var error))
            throw Fail(jwksUri, error);

        return SecretKeyCollectionFactory.Create(keys);
    }

    private OpenIdProviderException Fail(string jwksUri, string reason)
    {
        Logger.ProviderKeySetFetchFailed(jwksUri, reason, null);
        return new OpenIdProviderException(reason);
    }
}
