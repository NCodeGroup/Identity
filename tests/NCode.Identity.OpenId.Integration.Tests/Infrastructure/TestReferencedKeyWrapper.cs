// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using NCode.Secrets.RemoteKeys;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// A key wrapper that stands in for a key management service a tenant controls: every key reference names its own
/// AES-256-GCM key, which a test can revoke and restore. A revoked key wraps and unwraps nothing, as a key that its
/// owner disabled or whose grant the owner withdrew. A key that denies the deployment's identity is reached only
/// through an access identity that the test granted on it. It is registered as NCode.Secrets'
/// <see cref="IRemoteKeyWrapper"/>, so it reaches secret persistence through the adapter that every key management
/// service does.
/// </summary>
public sealed class TestReferencedKeyWrapper : IRemoteKeyWrapper
{
    /// <summary>
    /// The name that identifies this wrapper.
    /// </summary>
    public const string WrapperName = "test-tenant-kms";

    /// <summary>
    /// The prefix that every key reference starts with.
    /// </summary>
    public const string ReferencePrefix = "test-key-";

    /// <summary>
    /// The prefix that every access identity starts with.
    /// </summary>
    public const string AccessIdentityPrefix = "test-identity-";

    private const int KeySizeBytes = 32;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;

    private ConcurrentDictionary<string, byte[]> Keys { get; } = new(StringComparer.Ordinal);

    private ConcurrentDictionary<string, bool> RevokedReferences { get; } =
        new(StringComparer.Ordinal);

    private ConcurrentDictionary<string, bool> DeniedDeploymentReferences { get; } =
        new(StringComparer.Ordinal);

    private ConcurrentDictionary<(string KeyReference, string Identity), bool> Grants { get; } =
        new();

    private ConcurrentQueue<string> SeenBindings { get; } = new();

    /// <inheritdoc />
    public string Name => WrapperName;

    /// <inheritdoc />
    public bool BindsContext => true;

    /// <summary>
    /// Gets every access binding that a wrap or an unwrap through an access identity presented, in order.
    /// </summary>
    public IReadOnlyList<string> Bindings => [.. SeenBindings];

    /// <summary>
    /// Denies the deployment's own identity on a key, so that wrapping and unwrapping without an access identity fails.
    /// </summary>
    /// <param name="keyReference">The reference to the key.</param>
    public void DenyDeploymentIdentity(string keyReference) =>
        DeniedDeploymentReferences[keyReference] = true;

    /// <summary>
    /// Grants an access identity on a key, so that wrapping and unwrapping through the identity succeeds.
    /// </summary>
    /// <param name="keyReference">The reference to the key.</param>
    /// <param name="identity">The access identity.</param>
    public void Grant(string keyReference, string identity) =>
        Grants[(keyReference, identity)] = true;

    /// <summary>
    /// Revokes a key, so that wrapping and unwrapping through it fails until it is restored.
    /// </summary>
    /// <param name="keyReference">The reference to the key.</param>
    public void Revoke(string keyReference) => RevokedReferences[keyReference] = true;

    /// <summary>
    /// Restores a revoked key, so that it wraps and unwraps again.
    /// </summary>
    /// <param name="keyReference">The reference to the key.</param>
    public void Restore(string keyReference) => RevokedReferences.TryRemove(keyReference, out _);

    /// <inheritdoc />
    public bool TryValidateKeyId(string keyId, [NotNullWhen(false)] out string? failure)
    {
        if (
            string.IsNullOrEmpty(keyId)
            || !keyId.StartsWith(ReferencePrefix, StringComparison.Ordinal)
        )
        {
            failure = $"The key identifier does not start with '{ReferencePrefix}'.";
            return false;
        }

        failure = null;
        return true;
    }

    /// <inheritdoc />
    public bool TryValidateIdentity(string identity, [NotNullWhen(false)] out string? failure)
    {
        if (
            string.IsNullOrEmpty(identity)
            || !identity.StartsWith(AccessIdentityPrefix, StringComparison.Ordinal)
        )
        {
            failure = $"The identity does not start with '{AccessIdentityPrefix}'.";
            return false;
        }

        failure = null;
        return true;
    }

    /// <inheritdoc />
    public bool TryGetLocation(string keyId, [NotNullWhen(true)] out string? location)
    {
        location = null;
        return false;
    }

    /// <inheritdoc />
    public ValueTask<RemoteKeyWrapResult> WrapAsync(
        RemoteKeyWrapRequest request,
        ReadOnlyMemory<byte> key,
        IBufferWriter<byte> ciphertext,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(ciphertext);

        cancellationToken.ThrowIfCancellationRequested();

        var keyId = request.KeyId;
        ThrowIfRevoked(keyId);
        ThrowIfNotReachable(keyId, request.Access);

        var aesKey = Keys.GetOrAdd(keyId, _ => RandomNumberGenerator.GetBytes(KeySizeBytes));

        var length = NonceSizeBytes + TagSizeBytes + key.Length;
        var buffer = ciphertext.GetSpan(length)[..length];
        var nonce = buffer[..NonceSizeBytes];
        var tag = buffer.Slice(NonceSizeBytes, TagSizeBytes);
        var encrypted = buffer[(NonceSizeBytes + TagSizeBytes)..];
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(aesKey, TagSizeBytes);
        aes.Encrypt(nonce, key.Span, encrypted, tag, request.Context.Span);
        ciphertext.Advance(length);

        var result = new RemoteKeyWrapResult { KeyId = keyId };
        return ValueTask.FromResult(result);
    }

    /// <inheritdoc />
    public ValueTask UnwrapAsync(
        RemoteKeyWrapRequest request,
        ReadOnlyMemory<byte> ciphertext,
        IBufferWriter<byte> key,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(key);

        cancellationToken.ThrowIfCancellationRequested();

        var keyId = request.KeyId;
        ThrowIfRevoked(keyId);
        ThrowIfNotReachable(keyId, request.Access);

        if (!Keys.TryGetValue(keyId, out var aesKey))
            throw new CryptographicException($"The key '{keyId}' does not exist.");

        var buffer = ciphertext.Span;
        if (buffer.Length < NonceSizeBytes + TagSizeBytes)
            throw new CryptographicException("The wrapped key is too short.");

        var nonce = buffer[..NonceSizeBytes];
        var tag = buffer.Slice(NonceSizeBytes, TagSizeBytes);
        var encrypted = buffer[(NonceSizeBytes + TagSizeBytes)..];

        var span = key.GetSpan(encrypted.Length)[..encrypted.Length];
        try
        {
            using var aes = new AesGcm(aesKey, TagSizeBytes);
            aes.Decrypt(nonce, encrypted, tag, span, request.Context.Span);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(span);
            throw;
        }

        key.Advance(encrypted.Length);
        return ValueTask.CompletedTask;
    }

    private void ThrowIfRevoked(string keyReference)
    {
        if (RevokedReferences.ContainsKey(keyReference))
            throw new CryptographicException($"The key '{keyReference}' is revoked.");
    }

    private void ThrowIfNotReachable(string keyReference, RemoteKeyAccess? access)
    {
        if (access is null)
        {
            if (DeniedDeploymentReferences.ContainsKey(keyReference))
            {
                throw new CryptographicException(
                    $"The key '{keyReference}' denies the deployment's identity."
                );
            }

            return;
        }

        SeenBindings.Enqueue(access.Binding ?? string.Empty);

        if (!Grants.ContainsKey((keyReference, access.Identity)))
        {
            throw new CryptographicException(
                $"The key '{keyReference}' does not grant the identity '{access.Identity}'."
            );
        }
    }
}
