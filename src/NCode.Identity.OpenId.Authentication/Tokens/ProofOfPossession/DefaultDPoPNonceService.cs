// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Tokens.ProofOfPossession;

/// <summary>
/// Provides the default implementation of the <see cref="IDPoPNonceService"/> abstraction over the coordination record
/// primitive, so a server-issued DPoP nonce (RFC 9449 §8) is recognized by every node that shares the provider. Issuing
/// a nonce creates a record that expires with it, and validating one reads that record, so a nonce the server never
/// issued is never stored and a nonce stays valid for every proof during its lifetime. A nonce is recorded in its
/// tenant's keyspace, so a nonce issued for one tenant is not accepted by another.
/// </summary>
internal sealed class DefaultDPoPNonceService(IRecordService records, TenantKeyspaces keyspaces)
    : IDPoPNonceService
{
    private const string Purpose = "dpop-nonce";
    private const int NonceByteLength = 16;

    private static TimeSpan NonceDuration { get; } = TimeSpan.FromMinutes(5);

    private static TimeToLive NonceLifetime { get; } = new(NonceDuration);

    /// <summary>
    /// Gets the value of a nonce's record, which only marks that the nonce was issued.
    /// </summary>
    private static ReadOnlyMemory<byte> Marker { get; } = new byte[] { 1 };

    /// <summary>
    /// Creates a DPoP nonce.
    /// </summary>
    /// <returns>The lowercase hexadecimal text of <see cref="NonceByteLength"/> random bytes, which are not sensitive
    /// because the server hands the nonce to the client.</returns>
    private static string CreateNonce()
    {
        using var owner = BufferFactory.RentRandom(
            NonceByteLength,
            isSensitive: false,
            out Span<byte> bytes
        );
        return BinaryTextEncoding.EncodeToString(bytes, BinaryTextFormat.HexLower);
    }

    private IRecordService Records { get; } = records;

    private TenantKeyspaces Keyspaces { get; } = keyspaces;

    /// <inheritdoc />
    public async ValueTask<string> IssueNonceAsync(
        OpenIdContext openIdContext,
        CancellationToken cancellationToken
    )
    {
        var nonce = CreateNonce();
        var keyspace = Keyspaces.ForTenant(openIdContext.Tenant.TenantId);
        var key = CoordinationKeys.Create(keyspace, Purpose, nonce);

        // A conflict is a live record for this value, which validates just the same.
        var lifetime = RecordLifetime.ForTimeToLive(NonceLifetime);
        await Records.CreateAsync(key, Marker, lifetime, null, cancellationToken);

        return nonce;
    }

    /// <inheritdoc />
    public async ValueTask<bool> ValidateNonceAsync(
        OpenIdContext openIdContext,
        string nonce,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrEmpty(nonce))
            return false;

        var keyspace = Keyspaces.ForTenant(openIdContext.Tenant.TenantId);
        var key = CoordinationKeys.Create(keyspace, Purpose, nonce);
        var record = await Records.ReadAsync(key, null, cancellationToken);
        return record is not null;
    }
}
