// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using NCode.Buffers;
using NCode.Coordination;

namespace NCode.Identity.OpenId.Authentication.Coordination;

/// <summary>
/// Builds the coordination keys a feature records from values the request supplies. A key is the feature's purpose
/// followed by the base64url SHA-256 of the length-prefixed UTF-8 components, the digest <c>ExpiringKeys.Create</c>
/// uses. The length prefixes keep distinct component lists distinct, and the digest bounds the key's length and keeps
/// the values, such as a <c>jti</c> or a nonce, out of the store.
/// </summary>
// DefaultLocalAccountEmailCodes.CreateKey in NCode.Identity.OpenId.Accounts.Authentication copies this digest, and
// CreateKey_Always_MatchesTheCoordinationKeysOfTheOtherLimits pins the two together: change them together.
internal static class CoordinationKeys
{
    /// <summary>
    /// Builds the key for a record of the given purpose from its identifying components.
    /// </summary>
    /// <param name="keyspace">The keyspace the key belongs to, such as a tenant's.</param>
    /// <param name="purpose">The kind of record.</param>
    /// <param name="components">The values that identify the record within its purpose.</param>
    /// <returns>The key, whose segments are the purpose and the digest.</returns>
    public static CoordinationKey Create(
        Keyspace keyspace,
        string purpose,
        params ReadOnlySpan<string> components
    )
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

        var encodedDigest = BinaryTextEncoding.EncodeToString(
            digest,
            BinaryTextFormat.Base64UrlStrict
        );

        return keyspace.CreateKey(purpose, encodedDigest);
    }
}
