// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using NCode.Buffers;

namespace NCode.Identity.Cryptography;

/// <summary>
/// Provides a default implementation for the <see cref="ICryptoService"/> abstraction.
/// </summary>
/// <remarks>
/// Encodings are the registered <see cref="IBinaryEncoder"/> strategies, resolved by name; hash algorithms are the
/// framework's <see cref="HashAlgorithmName"/> names, computed by <see cref="CryptographicOperations"/>.
/// </remarks>
// See ADR-1150.
internal class DefaultCryptoService : ICryptoService
{
    private const int MaxHashByteCount = 512 >> 3;
    private const int MaxStackAlloc = 512 >> 3;

    private FrozenDictionary<string, IBinaryEncoder> BinaryEncoders { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultCryptoService"/> class.
    /// </summary>
    /// <param name="binaryEncoders">The registered encoders, each under a distinct name.</param>
    /// <exception cref="InvalidOperationException">Two encoders are registered under the same name.</exception>
    public DefaultCryptoService(IEnumerable<IBinaryEncoder> binaryEncoders)
    {
        var encoders = new Dictionary<string, IBinaryEncoder>(StringComparer.Ordinal);
        foreach (var encoder in binaryEncoders)
        {
            if (!encoders.TryAdd(encoder.Name, encoder))
            {
                throw new InvalidOperationException(
                    $"The binary encoding '{encoder.Name}' is registered more than once."
                );
            }
        }

        BinaryEncoders = encoders.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private IBinaryEncoder GetBinaryEncoder(string binaryEncoding) =>
        BinaryEncoders.TryGetValue(binaryEncoding, out var encoder)
            ? encoder
            : throw new ArgumentException(
                $"The binary encoding '{binaryEncoding}' is not registered.",
                nameof(binaryEncoding)
            );

    /// <inheritdoc />
    public void GenerateBytes(Span<byte> destination) => RandomNumberGenerator.Fill(destination);

    /// <inheritdoc />
    public string EncodeBinary(ReadOnlySpan<byte> data, string binaryEncoding) =>
        GetBinaryEncoder(binaryEncoding).Encode(data);

    /// <inheritdoc />
    public string GenerateKey(int byteLength, string binaryEncoding)
    {
        var encoder = GetBinaryEncoder(binaryEncoding);
        using var lease = BufferFactory.RentRandom(
            byteLength,
            isSensitive: true,
            out Span<byte> bytes
        );
        return encoder.Encode(bytes);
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
        string binaryEncoding
    )
    {
        var encoder = GetBinaryEncoder(binaryEncoding);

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
            return encoder.Encode(hashBytes[..bytesWritten]);
        }

        var heapHash = CryptographicOperations.HashData(hashAlgorithm, data);
        return encoder.Encode(heapHash);
    }

    /// <inheritdoc />
    public string HashValue(
        string data,
        HashAlgorithmName hashAlgorithm,
        string binaryEncoding,
        Encoding? encoding = null
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        var effectiveEncoding = encoding ?? SecureEncoding.UTF8;
        var dataByteLength = effectiveEncoding.GetByteCount(data);
        if (dataByteLength <= MaxStackAlloc)
        {
            Span<byte> stackBytes = stackalloc byte[dataByteLength];
            using var stackLifetime = stackBytes.GetSecureLifetime();

            var bytesWritten = effectiveEncoding.GetBytes(data, stackBytes);
            Debug.Assert(bytesWritten == dataByteLength);

            return HashValue(stackBytes, hashAlgorithm, binaryEncoding);
        }

        using var lease = effectiveEncoding.RentBytes(
            data,
            isSensitive: true,
            out Span<byte> dataBytes
        );
        return HashValue(dataBytes, hashAlgorithm, binaryEncoding);
    }
}
