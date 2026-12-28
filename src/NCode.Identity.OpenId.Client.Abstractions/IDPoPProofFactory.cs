// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Client;

/// <summary>
/// Creates DPoP proofs (RFC 9449 §7) for requests that a caller sends to a resource server with a DPoP-bound access
/// token.
/// </summary>
[PublicAPI]
public interface IDPoPProofFactory
{
    /// <summary>
    /// Creates a proof that carries the <c>ath</c> claim of the access token, signed by the key of the client's DPoP
    /// key ring with the specified JWK thumbprint, and carrying the last nonce recorded for the client and the origin
    /// of the request URI.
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
    /// Keeps the <c>DPoP-Nonce</c> that a resource server's response carries, for the client's next proof to the origin
    /// of the request it answers (RFC 9449 §9). A response with no nonce, with more than one, or with a value that is
    /// not a nonce keeps nothing.
    /// </summary>
    /// <param name="registration">The client the server answered.</param>
    /// <param name="requestUri">The absolute <c>http</c> or <c>https</c> URI of the request that the server
    /// answered.</param>
    /// <param name="response">The server's response.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="requestUri"/> is not an absolute <c>http</c> or <c>https</c> URI.
    /// </exception>
    void RecordNonce(ClientRegistration registration, Uri requestUri, HttpResponseMessage response);

    /// <summary>
    /// Determines whether a resource server's response asks for a new nonce: a <c>401</c> whose DPoP challenge holds
    /// the <c>use_dpop_nonce</c> error and that carries the nonce (RFC 9449 §9). The caller retries such a request
    /// once.
    /// </summary>
    /// <param name="response">The server's response.</param>
    /// <returns><see langword="true"/> when the response asks for a new nonce; otherwise
    /// <see langword="false"/>.</returns>
    bool IsNonceChallenge(HttpResponseMessage response);
}
