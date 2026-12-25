// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using NCode.Buffers;

namespace NCode.Identity.OpenId.GlobalDirectory;

/// <summary>
/// Digests the identifier of an assertion or proof into the last segment of its replay record's key, so the directory's
/// assertion validator and a cell's management-token validator derive it the same way.
/// </summary>
public static class ReplayDigest
{
    /// <summary>
    /// Encodes a SHA-256 digest of the <paramref name="jti"/> as unpadded base64url, so a caller's <c>jti</c> cannot
    /// lengthen a key or collide with another's.
    /// </summary>
    /// <param name="thumbprint">
    /// The thumbprint of the key that made a proof, which the digest covers with its length so it cannot shift into the
    /// <paramref name="jti"/>, or <see langword="null"/> when the <paramref name="jti"/> alone is digested.
    /// </param>
    /// <param name="jti">The identifier of the assertion or proof.</param>
    /// <returns>The encoded digest.</returns>
    public static string Encode(string? thumbprint, string jti)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (thumbprint is not null)
        {
            Span<char> length = stackalloc char[16];
            thumbprint.Length.TryFormat(
                length,
                out var written,
                default,
                CultureInfo.InvariantCulture
            );
            AppendUtf8(hash, length[..written]);
            AppendUtf8(hash, ":");
            AppendUtf8(hash, thumbprint);
        }
        AppendUtf8(hash, jti);

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        hash.GetHashAndReset(digest);
        return BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.Base64UrlStrict);
    }

    private static void AppendUtf8(IncrementalHash hash, ReadOnlySpan<char> text)
    {
        var maxLength = SecureEncoding.UTF8.GetMaxByteCount(text.Length);
        using var lease = BufferFactory.Rent<byte>(
            maxLength,
            isSensitive: false,
            out Span<byte> buffer
        );
        var count = SecureEncoding.UTF8.GetBytes(text, buffer);
        hash.AppendData(buffer[..count]);
    }
}
