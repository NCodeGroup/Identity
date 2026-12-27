// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Authentication.Tokens.ProofOfPossession;

/// <summary>
/// Describes a DPoP proof to validate. The same validation covers both the token endpoint (no <see cref="AccessToken"/>)
/// and a protected resource (where <see cref="AccessToken"/> binds the proof to the presented token via the <c>ath</c>
/// claim, RFC 9449 §4.3).
/// </summary>
internal readonly record struct DPoPProofValidationRequest
{
    /// <summary>
    /// Gets the compact DPoP proof JWT from the <c>DPoP</c> request header.
    /// </summary>
    public required string ProofJwt { get; init; }

    /// <summary>
    /// Gets the HTTP method of the request the proof is bound to (the <c>htm</c> claim).
    /// </summary>
    public required string HttpMethod { get; init; }

    /// <summary>
    /// Gets the HTTP target URI of the request the proof is bound to (the <c>htu</c> claim), without query or fragment.
    /// </summary>
    public required string HttpUri { get; init; }

    /// <summary>
    /// Gets the effective settings that govern the accepted algorithms, proof lifetime, and nonce requirement.
    /// </summary>
    public required IReadOnlySettingCollection Settings { get; init; }

    /// <summary>
    /// Gets the access token the proof must be bound to via its <c>ath</c> claim when presented at a protected
    /// resource, or <see langword="null"/> at the token endpoint (where no <c>ath</c> is expected).
    /// </summary>
    public string? AccessToken { get; init; }

    /// <summary>
    /// Gets the RFC 7638 JWK thumbprint the request is bound to, such as the <c>cnf.jkt</c> of the access token
    /// presented at a protected resource, or <see langword="null"/> when the request is bound to no key.
    /// </summary>
    public string? ExpectedJwkThumbprint { get; init; }
}
