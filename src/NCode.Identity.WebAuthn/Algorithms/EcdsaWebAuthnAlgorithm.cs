// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Formats.Asn1;
using System.Security.Cryptography;
using NCode.Secrets.Keys;

namespace NCode.Identity.WebAuthn.Algorithms;

/// <summary>
/// Provides an ECDSA signature algorithm of one curve, whose signatures WebAuthn gives as an ASN.1 DER sequence.
/// </summary>
/// <param name="identifier">The COSE identifier of the algorithm.</param>
/// <param name="curveName">The name of the curve the key must be on, such as <c>P-256</c>.</param>
/// <param name="hash">The hash algorithm of the signature.</param>
/// <param name="fieldSizeBytes">The size in bytes of each of the two integers of the IEEE P1363 signature.</param>
// See ADR-1568.
internal sealed class EcdsaWebAuthnAlgorithm(
    int identifier,
    string curveName,
    HashAlgorithmName hash,
    int fieldSizeBytes
) : IWebAuthnSignatureAlgorithm
{
    /// <inheritdoc />
    public int Identifier { get; } = identifier;

    /// <inheritdoc />
    public bool IsKeyCompatible(SecretKey publicKey) =>
        publicKey is EccSecretKey key
        && string.Equals(key.CurveName, curveName, StringComparison.Ordinal);

    /// <inheritdoc />
    public bool Verify(SecretKey publicKey, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        if (publicKey is not EccSecretKey key || !IsKeyCompatible(key))
            return false;

        Span<byte> p1363 = stackalloc byte[fieldSizeBytes * 2];
        if (!TryConvertDerToP1363(signature, p1363))
            return false;

        return key.VerifyData(data, p1363, hash);
    }

    /// <summary>
    /// Converts a DER encoded ECDSA signature to the fixed-width form that the key verifies.
    /// </summary>
    /// <param name="der">The DER encoded signature.</param>
    /// <param name="p1363">The destination of the fixed-width signature.</param>
    /// <returns><see langword="true"/> when the signature is well formed and fits the curve; otherwise,
    /// <see langword="false"/>.</returns>
    private bool TryConvertDerToP1363(ReadOnlySpan<byte> der, Span<byte> p1363)
    {
        try
        {
            var derBytes = der.ToArray();
            var reader = new AsnReader(derBytes, AsnEncodingRules.DER);
            var sequence = reader.ReadSequence();
            reader.ThrowIfNotEmpty();

            var r = sequence.ReadIntegerBytes().Span;
            var s = sequence.ReadIntegerBytes().Span;
            sequence.ThrowIfNotEmpty();

            p1363.Clear();
            return TryCopyInteger(r, p1363[..fieldSizeBytes])
                && TryCopyInteger(s, p1363[fieldSizeBytes..]);
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Copies a DER integer right-aligned into a fixed-width field.
    /// </summary>
    /// <param name="value">The DER integer.</param>
    /// <param name="destination">The fixed-width field.</param>
    /// <returns><see langword="true"/> when the integer fits the field; otherwise, <see langword="false"/>.</returns>
    private static bool TryCopyInteger(ReadOnlySpan<byte> value, Span<byte> destination)
    {
        // a DER integer is signed and gets a leading zero byte when its high bit is set
        if (value.Length > 1 && value[0] == 0)
            value = value[1..];

        if (value.Length > destination.Length)
            return false;

        value.CopyTo(destination[(destination.Length - value.Length)..]);
        return true;
    }
}
