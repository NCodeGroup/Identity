// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using NCode.Secrets.Keys;

namespace NCode.Identity.WebAuthn.Algorithms;

/// <summary>
/// Provides the RSASSA-PKCS1-v1_5 signature algorithm with SHA-256 (RS256) for keys of at least 2048 bits.
/// </summary>
// See ADR-1568.
internal sealed class RsaPkcs1WebAuthnAlgorithm : IWebAuthnSignatureAlgorithm
{
    /// <summary>
    /// The smallest RSA key size in bits that the algorithm accepts.
    /// </summary>
    private const int MinimumKeySizeBits = 2048;

    /// <inheritdoc />
    public int Identifier => WebAuthnAlgorithms.Rs256;

    /// <inheritdoc />
    public bool IsKeyCompatible(SecretKey publicKey) =>
        publicKey is RsaSecretKey && publicKey.KeySizeBits >= MinimumKeySizeBits;

    /// <inheritdoc />
    public bool Verify(SecretKey publicKey, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        if (publicKey is not RsaSecretKey key || !IsKeyCompatible(key))
            return false;

        return key.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }
}
