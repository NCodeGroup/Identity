// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Secrets.Keys;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Provides a signature algorithm that a WebAuthn credential may use, which is registered by its COSE identifier.
/// </summary>
// See ADR-1568.
[PublicAPI]
public interface IWebAuthnSignatureAlgorithm
{
    /// <summary>
    /// Gets the COSE identifier of the algorithm.
    /// </summary>
    int Identifier { get; }

    /// <summary>
    /// Determines whether a public key suits the algorithm.
    /// </summary>
    /// <param name="publicKey">The public key to check.</param>
    /// <returns><see langword="true"/> when the key suits the algorithm; otherwise, <see langword="false"/>.</returns>
    bool IsKeyCompatible(SecretKey publicKey);

    /// <summary>
    /// Verifies a signature.
    /// </summary>
    /// <param name="publicKey">The public key of the credential.</param>
    /// <param name="data">The data that is signed.</param>
    /// <param name="signature">
    /// The signature as WebAuthn gives it: DER for ECDSA and PKCS #1 v1.5 for RSA.
    /// </param>
    /// <returns><see langword="true"/> when the signature is valid; otherwise, <see langword="false"/>.</returns>
    bool Verify(SecretKey publicKey, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature);
}
