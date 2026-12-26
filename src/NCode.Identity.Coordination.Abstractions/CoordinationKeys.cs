// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using JetBrains.Annotations;
using NCode.Buffers;
using NCode.Coordination;

namespace NCode.Identity.Coordination;

/// <summary>
/// Builds the coordination keys a feature records from values the request supplies. A key is the feature's purpose
/// followed by the digest of its identifying values: the base64url SHA-256 of each value's big-endian 32-bit UTF-8 byte
/// count and its UTF-8 bytes. The length prefixes keep distinct lists of values distinct, and the digest bounds the
/// key's length and keeps the values, such as a <c>jti</c> or a nonce, out of the store.
/// </summary>
// See ADR-1554.
[PublicAPI]
public static class CoordinationKeys
{
    /// <summary>
    /// Builds the key for a record of the given purpose from its identifying values.
    /// </summary>
    /// <param name="keyspace">The keyspace the key belongs to, such as a tenant's.</param>
    /// <param name="purpose">The kind of record.</param>
    /// <param name="components">The values that identify the record within its purpose.</param>
    /// <returns>The key, whose segments are the purpose and the digest of <paramref name="components"/>.</returns>
    /// <exception cref="EncoderFallbackException">
    /// Thrown when a value holds a UTF-16 surrogate that is not half of a pair.
    /// </exception>
    public static CoordinationKey Create(
        Keyspace keyspace,
        string purpose,
        params ReadOnlySpan<string> components
    )
    {
        ArgumentNullException.ThrowIfNull(keyspace);

        var digest = ComputeDigest(components);
        return keyspace.CreateKey(purpose, digest);
    }

    /// <summary>
    /// Computes the digest of a list of values: the base64url SHA-256 of each value's big-endian 32-bit UTF-8 byte
    /// count and its UTF-8 bytes.
    /// </summary>
    /// <param name="components">The values the digest covers.</param>
    /// <returns>The 43 characters of the base64url digest.</returns>
    /// <exception cref="EncoderFallbackException">
    /// Thrown when a value holds a UTF-16 surrogate that is not half of a pair.
    /// </exception>
    public static string ComputeDigest(params ReadOnlySpan<string> components)
    {
        using var buffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);

        foreach (var component in components)
        {
            var length = SecureEncoding.UTF8.GetByteCount(component);
            var lengthSpan = buffer.GetSpan(sizeof(int));
            BinaryPrimitives.WriteInt32BigEndian(lengthSpan, length);
            buffer.Advance(sizeof(int));
            SecureEncoding.UTF8.GetBytes(component, buffer);
        }

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(buffer.WrittenSpan, digest);

        return BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.Base64UrlStrict);
    }
}
