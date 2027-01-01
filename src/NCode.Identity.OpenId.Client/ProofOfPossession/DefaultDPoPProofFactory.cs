// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Jose.DPoP.Http.Nonces;
using NCode.Jose.DPoP.Http.Protocol;

namespace NCode.Identity.OpenId.Client.ProofOfPossession;

/// <summary>
/// The default <see cref="IDPoPProofFactory"/>, which signs with the pinned key of the client's DPoP key ring.
/// </summary>
internal class DefaultDPoPProofFactory(
    IProviderMetadataResolver metadataResolver,
    DPoPKeyResolver keyResolver,
    DPoPNonceStore nonceStore
) : IDPoPProofFactory
{
    private IProviderMetadataResolver MetadataResolver { get; } = metadataResolver;
    private DPoPKeyResolver KeyResolver { get; } = keyResolver;
    private DPoPNonceStore NonceStore { get; } = nonceStore;

    /// <inheritdoc />
    public async ValueTask<string> CreateResourceProofAsync(
        ClientRegistration registration,
        string jwkThumbprint,
        HttpMethod method,
        Uri requestUri,
        string accessToken,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentException.ThrowIfNullOrEmpty(jwkThumbprint);
        ArgumentNullException.ThrowIfNull(method);
        ValidateRequestUri(requestUri);
        ArgumentException.ThrowIfNullOrEmpty(accessToken);

        var metadata = await MetadataResolver.GetMetadataAsync(
            registration.Authority,
            registration.Transport,
            cancellationToken
        );

        var key =
            KeyResolver.Resolve(registration, metadata, jwkThumbprint)
            ?? throw new InvalidOperationException(
                $"The client '{registration.ClientId}' cannot create a DPoP proof: the provider '{registration.Authority}' does not support DPoP with its key ring."
            );

        return await key.CreateProofAsync(method, requestUri, accessToken, cancellationToken);
    }

    /// <inheritdoc />
    public void RecordNonce(
        ClientRegistration registration,
        Uri requestUri,
        HttpResponseMessage response
    )
    {
        ArgumentNullException.ThrowIfNull(registration);
        ValidateRequestUri(requestUri);
        ArgumentNullException.ThrowIfNull(response);

        if (!DPoPNonceHeader.TryRead(response, out var nonce))
            return;

        var nonceKey = DPoPNonceKey.Create(registration.ClientId, requestUri);
        NonceStore.SetNonce(nonceKey, nonce);
    }

    /// <inheritdoc />
    public bool IsNonceChallenge(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);

        return UseNonceChallenge.IsInChallenge(response)
            && DPoPNonceHeader.TryRead(response, out _);
    }

    private static void ValidateRequestUri(Uri requestUri)
    {
        ArgumentNullException.ThrowIfNull(requestUri);

        if (
            !requestUri.IsAbsoluteUri
            || (requestUri.Scheme != Uri.UriSchemeHttp && requestUri.Scheme != Uri.UriSchemeHttps)
        )
            throw new ArgumentException(
                "The request URI must be an absolute http or https URI.",
                nameof(requestUri)
            );
    }
}
