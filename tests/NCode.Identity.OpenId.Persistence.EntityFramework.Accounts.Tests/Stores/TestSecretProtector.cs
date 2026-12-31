// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using NCode.Buffers;
using NCode.Identity.Secrets.Persistence.Protection;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Accounts.Stores;

/// <summary>
/// A reversible stand-in for <see cref="ISecretProtector"/> that writes <c>enc:</c>, a fixed-length tag of the context
/// it protected under and the Base64 of each plaintext byte XOR <c>0x5A</c>, and refuses to unprotect a value under any
/// other context.
/// </summary>
internal sealed class TestSecretProtector(SecretOwner owner) : ISecretProtector
{
    private const string Prefix = "enc:";
    private const int ContextTagLength = 8;
    private const byte Mask = 0x5A;

    public SecretOwner Owner { get; } = owner;

    public int GetProtectedLength(int plaintextLength) =>
        Prefix.Length + ContextTagLength + 4 * ((plaintextLength + 2) / 3);

    public int GetMaxPlaintextLength(int protectedLength) =>
        protectedLength < Prefix.Length + ContextTagLength
            ? 0
            : (protectedLength - Prefix.Length - ContextTagLength) / 4 * 3;

    public void Protect<TWriter>(
        ReadOnlySpan<byte> plaintext,
        SecretProtectionContext context,
        ref TWriter destination
    )
        where TWriter : IBufferWriter<char>, allows ref struct
    {
        var masked = plaintext.ToArray();
        for (var i = 0; i < masked.Length; i++)
        {
            masked[i] ^= Mask;
        }

        var encoded = BinaryTextEncoding.EncodeToString(masked, BinaryTextFormat.Base64);
        var value = Prefix + GetContextTag(context) + encoded;

        var span = destination.GetSpan(value.Length);
        value.CopyTo(span);
        destination.Advance(value.Length);
    }

    public void Unprotect<TWriter>(
        ReadOnlySpan<char> protectedValue,
        SecretProtectionContext context,
        ref TWriter destination
    )
        where TWriter : IBufferWriter<byte>, allows ref struct
    {
        var value = protectedValue.ToString();
        var tagStart = Prefix.Length;
        var tag = GetContextTag(context);
        var hasPrefix = value.StartsWith(Prefix, StringComparison.Ordinal);
        if (
            !hasPrefix
            || !string.Equals(
                value.Substring(tagStart, ContextTagLength),
                tag,
                StringComparison.Ordinal
            )
        )
        {
            throw new CryptographicException("The value was not protected for this context.");
        }

        var encoded = value.AsSpan(tagStart + ContextTagLength);
        var masked = BinaryTextEncoding.DecodeToArray(encoded, BinaryTextFormat.Base64);
        for (var i = 0; i < masked.Length; i++)
        {
            masked[i] ^= Mask;
        }

        var span = destination.GetSpan(masked.Length);
        masked.CopyTo(span);
        destination.Advance(masked.Length);
    }

    public void Rewrap<TWriter>(
        ReadOnlySpan<char> protectedValue,
        SecretProtectionContext context,
        ref TWriter destination
    )
        where TWriter : IBufferWriter<char>, allows ref struct
    {
        var span = destination.GetSpan(protectedValue.Length);
        protectedValue.CopyTo(span);
        destination.Advance(protectedValue.Length);
    }

    private static string GetContextTag(SecretProtectionContext context)
    {
        var text = context.Purpose + "|" + context.ItemId;
        var encoding = new UTF8Encoding(
            encoderShouldEmitUTF8Identifier: false,
            throwOnInvalidBytes: true
        );
        var bytes = encoding.GetBytes(text);
        var hash = SHA256.HashData(bytes);
        var tagBytes = hash.AsSpan(0, ContextTagLength / 4 * 3);
        return BinaryTextEncoding.EncodeToString(tagBytes, BinaryTextFormat.Base64);
    }
}
