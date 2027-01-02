// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;

namespace NCode.Identity.WebAuthn.Algorithms;

/// <summary>
/// Provides the COSE identifiers of the signature algorithms that WebAuthn registers by default, and their instances.
/// </summary>
// See ADR-1568.
internal static class WebAuthnAlgorithms
{
    /// <summary>
    /// The COSE identifier of ECDSA with P-256 and SHA-256.
    /// </summary>
    public const int Es256 = -7;

    /// <summary>
    /// The COSE identifier of ECDSA with P-384 and SHA-384.
    /// </summary>
    public const int Es384 = -35;

    /// <summary>
    /// The COSE identifier of ECDSA with P-521 and SHA-512.
    /// </summary>
    public const int Es512 = -36;

    /// <summary>
    /// The COSE identifier of RSASSA-PKCS1-v1_5 with SHA-256.
    /// </summary>
    public const int Rs256 = -257;

    /// <summary>
    /// Creates the default algorithms in the order ES256, ES384, ES512 and RS256.
    /// </summary>
    /// <returns>The four algorithms.</returns>
    public static IReadOnlyList<IWebAuthnSignatureAlgorithm> CreateDefaults() =>
        [
            new EcdsaWebAuthnAlgorithm(Es256, "P-256", HashAlgorithmName.SHA256, 32),
            new EcdsaWebAuthnAlgorithm(Es384, "P-384", HashAlgorithmName.SHA384, 48),
            new EcdsaWebAuthnAlgorithm(Es512, "P-521", HashAlgorithmName.SHA512, 66),
            new RsaPkcs1WebAuthnAlgorithm(),
        ];
}
