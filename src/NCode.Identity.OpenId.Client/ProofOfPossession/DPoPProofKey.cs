// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Jose.Credentials;
using NCode.Jose.DPoP;
using NCode.Jose.DPoP.Http.Nonces;
using NCode.Jose.DPoP.Http.Protocol;

namespace NCode.Identity.OpenId.Client.ProofOfPossession;

/// <summary>
/// A DPoP signing key chosen for one operation, with the JWK thumbprint (<c>jkt</c>) tokens are bound to. Its proofs
/// carry the nonce the server of a request's origin last gave the client, which NCode.Jose's
/// <see cref="DPoPNonceStore"/> keeps.
/// </summary>
internal sealed class DPoPProofKey(
    IDPoPProofService proofService,
    DPoPNonceStore nonceStore,
    string clientName,
    JoseSigningCredentials credentials,
    string jwkThumbprint
)
{
    private IDPoPProofService ProofService { get; } = proofService;
    private DPoPNonceStore NonceStore { get; } = nonceStore;
    private string ClientName { get; } = clientName;

    public JoseSigningCredentials Credentials { get; } = credentials;

    public string JwkThumbprint { get; } = jwkThumbprint;

    public ValueTask<string> CreateProofAsync(
        HttpMethod method,
        Uri requestUri,
        string? accessToken,
        CancellationToken cancellationToken
    )
    {
        var nonceKey = DPoPNonceKey.Create(ClientName, requestUri);
        var options = new DPoPProofCreationParameters
        {
            SigningCredentials = Credentials,
            HttpMethod = method.Method,
            HttpUri = requestUri.AbsoluteUri,
            AccessToken = accessToken,
            Nonce = NonceStore.GetNonce(nonceKey),
        };
        return ProofService.CreateProofAsync(options, cancellationToken);
    }

    /// <summary>
    /// Keeps the nonce a server gave for the origin of a request; a value that is not a nonce is ignored.
    /// </summary>
    public void RecordNonce(Uri requestUri, string nonce)
    {
        if (!DPoPNonceHeader.IsNonce(nonce))
            return;

        var nonceKey = DPoPNonceKey.Create(ClientName, requestUri);
        NonceStore.SetNonce(nonceKey, nonce);
    }
}
