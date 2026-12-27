// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Client;

/// <summary>
/// Creates DPoP proofs (RFC 9449 §7) for requests that a caller sends to a resource server with a DPoP-bound access token.
/// </summary>
[PublicAPI]
public interface IDPoPProofFactory
{
    /// <summary>
    /// Creates a proof that carries the <c>ath</c> claim of the access token, signed by the key of the client's DPoP key ring
    /// with the specified JWK thumbprint, and carrying the last nonce recorded for the origin of the request URI.
    /// </summary>
    /// <param name="registration">The client that owns the DPoP key.</param>
    /// <param name="jwkThumbprint">The JWK thumbprint (<c>jkt</c>) of the key the access token is bound to.</param>
    /// <param name="method">The HTTP method of the request.</param>
    /// <param name="requestUri">The absolute <c>http</c> or <c>https</c> URI of the request.</param>
    /// <param name="accessToken">The access token that the proof is bound to.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    /// <exception cref="ArgumentException">
    /// An argument is empty, or <paramref name="requestUri"/> is not an absolute <c>http</c> or <c>https</c> URI.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The client has no DPoP key ring, or no key with the thumbprint.
    /// </exception>
    /// <exception cref="OpenIdProviderException">
    /// The provider's metadata cannot be retrieved, or it advertises no DPoP signing algorithm that the key can use.
    /// </exception>
    ValueTask<string> CreateResourceProofAsync(
        ClientRegistration registration,
        string jwkThumbprint,
        HttpMethod method,
        Uri requestUri,
        string accessToken,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Stores the <c>DPoP-Nonce</c> that a resource server returned to a client, for the client's next proof to its
    /// origin. The caller retries a <c>use_dpop_nonce</c> challenge once.
    /// </summary>
    /// <param name="registration">The client the server answered.</param>
    /// <param name="requestUri">The absolute <c>http</c> or <c>https</c> URI of the request that the server answered.</param>
    /// <param name="nonce">The nonce from the <c>DPoP-Nonce</c> response header.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="nonce"/> is empty or holds a character a nonce may not hold, or <paramref name="requestUri"/> is
    /// not an absolute <c>http</c> or <c>https</c> URI.
    /// </exception>
    void RecordNonce(ClientRegistration registration, Uri requestUri, string nonce);
}
