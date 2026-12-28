// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using JetBrains.Annotations;
using NCode.Buffers;

namespace NCode.Identity.Cryptography;

/// <summary>
/// Provides the ability to generate random bytes, generate random keys and hash values, each key and hash as text in an
/// NCode.Buffers <see cref="BinaryTextFormat"/>.
/// </summary>
[PublicAPI]
public interface ICryptoService
{
    /// <summary>
    /// Generates a sequence of cryptographically strong random bytes.
    /// </summary>
    /// <param name="destination">The span to fill with cryptographically strong random bytes.</param>
    void GenerateBytes(Span<byte> destination);

    /// <summary>
    /// Generates a random key of the specified length and returns an encoded string of the key.
    /// </summary>
    /// <param name="byteLength">Specifies the number of random bytes to generate.</param>
    /// <param name="format">The text format of the key.</param>
    /// <returns>The newly generated random bytes encoded as a string.</returns>
    string GenerateKey(int byteLength, BinaryTextFormat format);

    /// <summary>
    /// Generates a random key of the specified length and writes its URL-safe Base64 text, without padding, straight
    /// into a <see cref="Secret{T}"/>, so the text is never held in a <see cref="string"/>. The caller disposes the
    /// secret.
    /// </summary>
    /// <param name="byteLength">Specifies the number of random bytes to generate. Must be greater than zero.</param>
    /// <returns>The newly generated random bytes as URL-safe Base64 text in a <see cref="Secret{T}"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="byteLength"/> is zero or negative.</exception>
    Secret<char> GenerateUrlSafeSecret(int byteLength);

    /// <summary>
    /// Hashes binary data and returns an encoded string of the hash.
    /// </summary>
    /// <param name="data">The binary data to hash.</param>
    /// <param name="hashAlgorithm">The hash algorithm, such as <see cref="HashAlgorithmName.SHA256"/>.</param>
    /// <param name="format">The text format of the hash.</param>
    /// <returns>The hash of the input value encoded as a string.</returns>
    string HashValue(
        ReadOnlySpan<byte> data,
        HashAlgorithmName hashAlgorithm,
        BinaryTextFormat format
    );

    /// <summary>
    /// Hashes a string value and returns an encoded string of the hash.
    /// </summary>
    /// <param name="data">The <see cref="string"/> to hash.</param>
    /// <param name="hashAlgorithm">The hash algorithm, such as <see cref="HashAlgorithmName.SHA256"/>.</param>
    /// <param name="format">The text format of the hash.</param>
    /// <param name="encoding">Specifies the encoding to use when converting the string to bytes. If <c>null</c>, a
    /// secure implementation of UTF-8 will be used that throws when invalid bytes are encountered.</param>
    /// <returns>The hash of the input value encoded as a string.</returns>
    string HashValue(
        string data,
        HashAlgorithmName hashAlgorithm,
        BinaryTextFormat format,
        Encoding? encoding = null
    );
}
