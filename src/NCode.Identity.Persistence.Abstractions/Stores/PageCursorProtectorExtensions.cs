// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Unicode;
using JetBrains.Annotations;
using NCode.Buffers;

namespace NCode.Identity.Persistence.Stores;

/// <summary>
/// Provides extension methods for <see cref="IPageCursorProtector"/>. The extensions are the form rules of a cursor
/// position: a surrogate key is its 16 big-endian bytes, a text key is its UTF-8 bytes, and anything else holds no key.
/// </summary>
[PublicAPI]
public static class PageCursorProtectorExtensions
{
    /// <summary>
    /// The length in bytes of a surrogate key.
    /// </summary>
    private const int KeyLength = 16;

    /// <summary>
    /// The size in bytes of the stack buffer that a text key is read into; a longer one is read into a rented buffer.
    /// </summary>
    private const int MaxStackAlloc = 512;

    /// <param name="protector">The <see cref="IPageCursorProtector"/> that protects the cursor.</param>
    extension(IPageCursorProtector protector)
    {
        /// <summary>
        /// Protects a surrogate key as the position where a page ends and returns the opaque cursor.
        /// </summary>
        /// <param name="collection">The name of the collection that the cursor pages.</param>
        /// <param name="key">The surrogate key of the last item on the page.</param>
        /// <returns>The opaque cursor, which is safe to hand to a caller.</returns>
        [PublicAPI]
        public string ProtectKey(string collection, Guid key)
        {
            ArgumentNullException.ThrowIfNull(protector);

            Span<byte> position = stackalloc byte[KeyLength];
            key.TryWriteBytes(position, bigEndian: true, out _);
            return protector.Protect(collection, position);
        }

        /// <summary>
        /// Reads the surrogate key where the previous page ended from a cursor.
        /// </summary>
        /// <param name="collection">The name of the collection that the cursor pages.</param>
        /// <param name="cursor">The cursor that a caller passed back.</param>
        /// <returns>
        /// The surrogate key of the last item on the previous page, or <c>null</c> when the cursor is <c>null</c> or
        /// empty, cannot be unprotected, or does not hold a surrogate key.
        /// </returns>
        [PublicAPI]
        public Guid? UnprotectKey(string collection, string? cursor)
        {
            ArgumentNullException.ThrowIfNull(protector);

            if (string.IsNullOrEmpty(cursor))
            {
                return null;
            }

            Span<byte> position = stackalloc byte[KeyLength];
            if (
                !protector.TryUnprotect(collection, cursor, position, out var bytesWritten)
                || bytesWritten != KeyLength
            )
            {
                return null;
            }

            return new Guid(position, bigEndian: true);
        }

        /// <summary>
        /// Protects a text key, such as an identifier, as the position where a page ends and returns the opaque cursor.
        /// </summary>
        /// <param name="collection">The name of the collection that the cursor pages.</param>
        /// <param name="text">The text key of the last item on the page, which is not empty.</param>
        /// <returns>The opaque cursor, which is safe to hand to a caller.</returns>
        [PublicAPI]
        public string ProtectText(string collection, string text)
        {
            ArgumentNullException.ThrowIfNull(protector);
            ArgumentException.ThrowIfNullOrEmpty(text);

            using var lease = SecureEncoding.UTF8.RentBytes(
                text,
                isSensitive: false,
                out Span<byte> position
            );
            return protector.Protect(collection, position);
        }

        /// <summary>
        /// Reads the text key where the previous page ended from a cursor.
        /// </summary>
        /// <param name="collection">The name of the collection that the cursor pages.</param>
        /// <param name="cursor">The cursor that a caller passed back.</param>
        /// <returns>
        /// The text key of the last item on the previous page, or <c>null</c> when the cursor is <c>null</c> or empty,
        /// cannot be unprotected, or does not hold a text key.
        /// </returns>
        [PublicAPI]
        public string? UnprotectText(string collection, string? cursor)
        {
            ArgumentNullException.ThrowIfNull(protector);

            if (string.IsNullOrEmpty(cursor))
            {
                return null;
            }

            // A cursor has at least as many characters as its position has bytes, so a position of any length fits.
            using var lease = BufferFactory.RentOrStack(
                stackalloc byte[MaxStackAlloc],
                cursor.Length,
                isSensitive: false,
                out var position
            );
            if (
                !protector.TryUnprotect(collection, cursor, position, out var bytesWritten)
                || bytesWritten == 0
            )
            {
                return null;
            }

            var bytes = position[..bytesWritten];
            return Utf8.IsValid(bytes) ? SecureEncoding.UTF8.GetString(bytes) : null;
        }
    }
}
