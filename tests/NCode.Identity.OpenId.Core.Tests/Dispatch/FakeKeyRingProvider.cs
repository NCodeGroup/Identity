// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Security.Cryptography;
using NCode.Buffers;
using NCode.Identity.Secrets.Persistence.Protection;

namespace NCode.Identity.OpenId.Core.Tests.Dispatch;

// A key ring whose values read k:<key id>|<payload>: a value that names a destroyed key does not load, and a value
// unprotects only for the context it was protected for.
internal sealed class FakeKeyRingProvider : ISecretProtectorProvider
{
    private HashSet<Guid> LiveKeys { get; } = [];

    private Dictionary<string, SecretProtectionContext> Contexts { get; } = [];

    public FakeKeyRingProvider()
    {
        Rotate();
    }

    public Guid ActiveKeyId { get; private set; }

    public Action? OnRewrap { get; set; }

    public void Rotate()
    {
        ActiveKeyId = Guid.CreateVersion7();
        LiveKeys.Add(ActiveKeyId);
    }

    public void Destroy(Guid keyId) => LiveKeys.Remove(keyId);

    public bool TryReadMasterKeyId(ReadOnlySpan<char> protectedValue, out Guid masterKeyId)
    {
        masterKeyId = Guid.Empty;
        return protectedValue.StartsWith("k:", StringComparison.Ordinal)
            && protectedValue.Length >= 39
            && Guid.TryParse(protectedValue.Slice(2, 36), out masterKeyId);
    }

    public string GetMasterKeyIdPrefix(Guid masterKeyId) => $"k:{masterKeyId:D}";

    public ValueTask<ISecretProtector> GetProtectorAsync(
        SecretOwner owner,
        IReadOnlyCollection<string> protectedValues,
        CancellationToken cancellationToken
    )
    {
        foreach (var value in protectedValues)
        {
            if (!TryReadMasterKeyId(value, out var keyId) || !LiveKeys.Contains(keyId))
                throw new CryptographicException("A master key that the value names is gone.");
        }

        return ValueTask.FromResult<ISecretProtector>(new Protector(this, owner));
    }

    public void Evict(SecretOwner owner) { }

    public void EvictAll() { }

    private sealed class Protector(FakeKeyRingProvider ring, SecretOwner owner) : ISecretProtector
    {
        public SecretOwner Owner { get; } = owner;

        public int GetProtectedLength(int plaintextLength) => 39 + 4 * ((plaintextLength + 2) / 3);

        public int GetMaxPlaintextLength(int protectedLength) =>
            protectedLength < 39 ? 0 : (protectedLength - 39) / 4 * 3;

        public void Protect<TWriter>(
            ReadOnlySpan<byte> plaintext,
            SecretProtectionContext context,
            ref TWriter destination
        )
            where TWriter : IBufferWriter<char>, allows ref struct
        {
            var body = BinaryTextEncoding.EncodeToString(plaintext, BinaryTextFormat.Base64);
            ring.Contexts[body] = context;
            Write($"k:{ring.ActiveKeyId:D}|{body}", ref destination);
        }

        public void Unprotect<TWriter>(
            ReadOnlySpan<char> protectedValue,
            SecretProtectionContext context,
            ref TWriter destination
        )
            where TWriter : IBufferWriter<byte>, allows ref struct
        {
            var body = ReadBody(protectedValue, context);
            var bytes = BinaryTextEncoding.DecodeToArray(body, BinaryTextFormat.Base64);
            var span = destination.GetSpan(bytes.Length);
            bytes.CopyTo(span);
            destination.Advance(bytes.Length);
        }

        public void Rewrap<TWriter>(
            ReadOnlySpan<char> protectedValue,
            SecretProtectionContext context,
            ref TWriter destination
        )
            where TWriter : IBufferWriter<char>, allows ref struct
        {
            var body = ReadBody(protectedValue, context);
            ring.OnRewrap?.Invoke();
            Write($"k:{ring.ActiveKeyId:D}|{body}", ref destination);
        }

        private string ReadBody(ReadOnlySpan<char> protectedValue, SecretProtectionContext context)
        {
            if (
                !ring.TryReadMasterKeyId(protectedValue, out var keyId)
                || !ring.LiveKeys.Contains(keyId)
            )
                throw new CryptographicException("The master key of the value is gone.");

            var body = protectedValue[39..].ToString();
            if (!ring.Contexts.TryGetValue(body, out var recorded) || recorded != context)
                throw new CryptographicException("The value was not protected for this context.");

            return body;
        }

        private static void Write<TWriter>(string value, ref TWriter destination)
            where TWriter : IBufferWriter<char>, allows ref struct
        {
            var span = destination.GetSpan(value.Length);
            value.CopyTo(span);
            destination.Advance(value.Length);
        }
    }
}
