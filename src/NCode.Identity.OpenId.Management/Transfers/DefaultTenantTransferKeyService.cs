// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Jose.Algorithms;
using NCode.Jose.JsonWebKeys;
using NCode.Secrets;
using NCode.Secrets.KeyMaterial;
using NCode.Secrets.Keys;

namespace NCode.Identity.OpenId.Management.Transfers;

/// <summary>
/// Provides the default implementation of <see cref="ITenantTransferKeyService"/>. It stores each key's PKCS#8 bytes
/// under a data protector in an <see cref="IRecordService"/> record of the host's <c>management</c> keyspace that
/// expires after <see cref="Lifetime"/>, so any node of the cell can take the key once, and it zeroes the private bytes
/// after each use.
/// </summary>
// See ADR-1514.
internal sealed class DefaultTenantTransferKeyService(
    ISecretKeyFactory secretKeyFactory,
    IJsonWebKeyProjectionCatalog jsonWebKeyProjectionCatalog,
    IDataProtectionProvider dataProtectionProvider,
    IRecordService recordService,
    IOptions<CoordinationHostOptions> hostOptions
) : ITenantTransferKeyService
{
    /// <summary>
    /// The purpose of the data protector that protects the stored private keys.
    /// </summary>
    internal const string ProtectorPurpose = "NCode.Identity.OpenId.Management.TransferKeys";

    /// <summary>
    /// The purpose of the key of a stored transfer key's record.
    /// </summary>
    internal const string KeyPurpose = "tenant-transfer-key";

    /// <summary>
    /// The segment the host's keyspace segments end with in the keyspace of the stored keys.
    /// </summary>
    private const int MaxStackKeyIdBytes = 256;

    internal const string KeyspaceSegment = "management";

    /// <summary>
    /// The <c>use</c> of a transfer key.
    /// </summary>
    internal const string KeyUse = SecretKeyUses.Encryption;

    /// <summary>
    /// The <c>alg</c> of a transfer key.
    /// </summary>
    internal const string KeyAlgorithm = AlgorithmNames.KeyManagement.EcdhEsAes256;

    private const int KeyIdSizeBytes = 16;

    /// <summary>
    /// The time that a transfer key lives before it expires.
    /// </summary>
    internal static TimeSpan Lifetime { get; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Gets the time to live of a stored key's record, <see cref="Lifetime"/>.
    /// </summary>
    private static TimeToLive KeyTimeToLive { get; } = new(Lifetime);

    /// <summary>
    /// Gets the lifetime of a stored key's record.
    /// </summary>
    private static RecordLifetime KeyLifetime { get; } =
        RecordLifetime.ForTimeToLive(KeyTimeToLive);

    /// <summary>
    /// Creates the keyspace of the stored keys: the host's cluster and keyspace segments, then
    /// <see cref="KeyspaceSegment"/>.
    /// </summary>
    /// <param name="options">The host's coordination options.</param>
    /// <returns>The keyspace.</returns>
    internal static Keyspace CreateKeyspace(CoordinationHostOptions options) =>
        new(options.Cluster, [.. options.KeyspaceSegments, KeyspaceSegment]);

    /// <summary>
    /// Creates the key of a stored key's record, whose segments are <see cref="KeyPurpose"/> and the base64url SHA-256
    /// digest of the <c>kid</c>'s UTF-8 bytes, so a <c>kid</c> a client supplies neither fills nor splits a segment.
    /// </summary>
    /// <param name="keyspace">The keyspace of the stored keys.</param>
    /// <param name="keyId">The <c>kid</c> of the transfer key.</param>
    /// <returns>The key.</returns>
    internal static CoordinationKey CreateKey(Keyspace keyspace, string keyId)
    {
        var byteCount = SecureEncoding.UTF8.GetByteCount(keyId);
        // A caller supplies the kid, so only a short one is encoded on the stack.
        using var lease = BufferFactory.RentOrStack(
            stackalloc byte[MaxStackKeyIdBytes],
            byteCount,
            isSensitive: false,
            out var keyIdBytes
        );
        SecureEncoding.UTF8.GetBytes(keyId, keyIdBytes);
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(keyIdBytes, digest);
        var encodedDigest = BinaryTextEncoding.EncodeToString(
            digest,
            BinaryTextFormat.Base64UrlStrict
        );
        return keyspace.CreateKey(KeyPurpose, encodedDigest);
    }

    /// <summary>
    /// Creates the <c>kid</c> of a transfer key.
    /// </summary>
    /// <returns>The base64url text, without padding, of <see cref="KeyIdSizeBytes"/> random bytes, which are not
    /// sensitive because the key's public JWK publishes them.</returns>
    private static string CreateKeyId()
    {
        using var owner = BufferFactory.RentRandom(
            KeyIdSizeBytes,
            isSensitive: false,
            out Span<byte> bytes
        );
        return BinaryTextEncoding.EncodeToString(bytes, BinaryTextFormat.Base64UrlStrict);
    }

    private ISecretKeyFactory SecretKeyFactory { get; } = secretKeyFactory;
    private IJsonWebKeyProjectionCatalog JsonWebKeyProjectionCatalog { get; } =
        jsonWebKeyProjectionCatalog;
    private IDataProtector Protector { get; } =
        dataProtectionProvider.CreateProtector(ProtectorPurpose);
    private IRecordService RecordService { get; } = recordService;
    private Keyspace TransferKeyspace { get; } = CreateKeyspace(hostOptions.Value);

    /// <inheritdoc />
    public async ValueTask<TenantTransferKey> CreateAsync(CancellationToken cancellationToken)
    {
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var pkcs8 = ecdh.ExportPkcs8PrivateKey();
        try
        {
            var keyId = CreateKeyId();
            var metadata = CreateMetadata(keyId);
            var secretKey = SecretKeyFactory.CreateEccPkcs8(metadata, pkcs8);

            if (
                !JsonWebKeyProjectionCatalog.TryGet(secretKey.KeyType, out var projection)
                || projection.ExportPublicKey(secretKey) is not { } jwk
            )
            {
                throw new InvalidOperationException(
                    "The transfer key's type cannot export a public key."
                );
            }

            var protectedPkcs8 = Protector.Protect(pkcs8);
            var key = CreateKey(TransferKeyspace, keyId);
            var created = await RecordService.CreateAsync(
                key,
                protectedPkcs8,
                KeyLifetime,
                options: null,
                cancellationToken
            );

            if (!created.IsWritten)
            {
                throw new InvalidOperationException("A transfer key with the same kid exists.");
            }

            return new TenantTransferKey { KeyId = keyId, Jwk = jwk.AsElement() };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs8);
        }
    }

    /// <inheritdoc />
    public async ValueTask<SecretKey?> TakeAsync(string keyId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyId);

        var key = CreateKey(TransferKeyspace, keyId);
        var taken = await RecordService.TakeAsync(key, options: null, cancellationToken);
        if (taken is null)
        {
            return null;
        }

        byte[]? pkcs8 = null;
        try
        {
            var protectedBytes = taken.Value.ToArray();
            pkcs8 = Protector.Unprotect(protectedBytes);
            var metadata = CreateMetadata(keyId);
            return SecretKeyFactory.CreateEccPkcs8(metadata, pkcs8);
        }
        catch (CryptographicException)
        {
            // A value that the protector cannot read is no key; the take already removed it.
            return null;
        }
        finally
        {
            if (pkcs8 is not null)
            {
                CryptographicOperations.ZeroMemory(pkcs8);
            }
        }
    }

    private static KeyMetadata CreateMetadata(string keyId) =>
        new()
        {
            KeyId = keyId,
            Use = KeyUse,
            Algorithm = KeyAlgorithm,
        };
}
