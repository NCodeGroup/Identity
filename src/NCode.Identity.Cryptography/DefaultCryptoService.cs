// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using NCode.Buffers;

namespace NCode.Identity.Cryptography;

/// <summary>
/// Provides a default implementation for the <see cref="ICryptoService"/> abstraction.
/// </summary>
/// <remarks>
/// Text formats are NCode.Buffers' <see cref="BinaryTextFormat"/> values, encoded by <see cref="BinaryTextEncoding"/>;
/// hash algorithms are the framework's <see cref="HashAlgorithmName"/> names, computed by
/// <see cref="CryptographicOperations"/>.
/// </remarks>
// See ADR-1190.
internal class DefaultCryptoService : ICryptoService
{
    private const int MaxHashByteCount = 512 >> 3;
    private const int MaxStackAlloc = 512 >> 3;

    /// <inheritdoc />
    public void GenerateBytes(Span<byte> destination) => RandomNumberGenerator.Fill(destination);

    /// <inheritdoc />
    public string GenerateKey(int byteLength, BinaryTextFormat format)
    {
        using var lease = BufferFactory.RentRandom(
            byteLength,
            isSensitive: true,
            out Span<byte> bytes
        );
        return BinaryTextEncoding.EncodeToString(bytes, format);
    }

    /// <inheritdoc />
    public Secret<char> GenerateUrlSafeSecret(int byteLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(byteLength);

        using var lease = BufferFactory.RentRandom(
            byteLength,
            isSensitive: true,
            out Span<byte> bytes
        );

        var encodedLength = BinaryTextEncoding.GetEncodedLength(
            byteLength,
            BinaryTextFormat.Base64UrlStrict
        );
        return Secret.Create<char, ReadOnlySpan<byte>>(
            encodedLength,
            bytes,
            static (chars, data) =>
            {
                var success = BinaryTextEncoding.TryEncode(
                    data,
                    BinaryTextFormat.Base64UrlStrict,
                    chars,
                    out _
                );
                if (!success)
                {
                    throw new InvalidOperationException(
                        "The generated key does not fit its encoded length."
                    );
                }
            }
        );
    }

    /// <inheritdoc />
    public string HashValue(
        ReadOnlySpan<byte> data,
        HashAlgorithmName hashAlgorithm,
        BinaryTextFormat format
    )
    {
        // A buffer the size of a SHA-512 digest fits every framework hash; a longer digest falls back to the heap.
        Span<byte> hashBytes = stackalloc byte[MaxHashByteCount];
        if (
            CryptographicOperations.TryHashData(
                hashAlgorithm,
                data,
                hashBytes,
                out var bytesWritten
            )
        )
        {
            return BinaryTextEncoding.EncodeToString(hashBytes[..bytesWritten], format);
        }

        var heapHash = CryptographicOperations.HashData(hashAlgorithm, data);
        return BinaryTextEncoding.EncodeToString(heapHash, format);
    }

    /// <inheritdoc />
    public string HashValue(
        string data,
        HashAlgorithmName hashAlgorithm,
        BinaryTextFormat format,
        Encoding? encoding = null
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        var effectiveEncoding = encoding ?? SecureEncoding.UTF8;
        var dataByteLength = effectiveEncoding.GetByteCount(data);
        using var lease = BufferFactory.RentOrStack(
            stackalloc byte[MaxStackAlloc],
            dataByteLength,
            isSensitive: true,
            out var dataBytes
        );

        var bytesWritten = effectiveEncoding.GetBytes(data, dataBytes);
        Debug.Assert(bytesWritten == dataByteLength);

        return HashValue(dataBytes, hashAlgorithm, format);
    }
}
