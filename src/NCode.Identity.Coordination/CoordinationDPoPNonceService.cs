// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Jose.DPoP;

namespace NCode.Identity.Coordination;

/// <summary>
/// Provides the <see cref="IDPoPNonceService"/> implementation over the coordination record primitive, so a
/// server-issued DPoP nonce (RFC 9449 §8) is recognized by every node that shares the provider. Issuing a nonce creates
/// a record that expires with it, and validating one reads that record, so a nonce the server never issued is never
/// stored and a nonce stays valid for every proof during its lifetime. A nonce is recorded in its partition's keyspace,
/// so a nonce issued in one partition, such as a tenant's, is not accepted by another. A nonce belongs to a partition,
/// so the two overloads without one throw <see cref="NotSupportedException"/>, as a partitioned service may; identity's
/// only caller, the DPoP proof validator, names the tenant's partition on every request.
/// </summary>
// See NCodeGroup/Jose ADR-1716: https://github.com/NCodeGroup/Jose/blob/v1.6.3/docs/decisions/1716-a-replay-cache-and-a-dpop-nonce-service-keep-a-separate-state-for-each-partition-a-caller-names.md
internal sealed class CoordinationDPoPNonceService(
    IRecordService records,
    IOptions<CoordinationHostOptions> hostOptions
) : IDPoPNonceService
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
    private static string CreateNonce() =>
        BinaryTextEncoding.CreateRandomString(NonceByteLength, BinaryTextFormat.HexLower);

    private static NotSupportedException CreateNotPartitionedException() =>
        new("A DPoP nonce belongs to a partition.");

    private IRecordService Records { get; } = records;

    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;

    /// <summary>
    /// Creates the keyspace of a partition's nonces: the host's cluster and keyspace segments, then the partition.
    /// </summary>
    /// <param name="partition">The partition, such as a tenant's identifier.</param>
    /// <returns>The keyspace.</returns>
    private Keyspace CreateKeyspace(string partition)
    {
        var options = HostOptions.Value;
        return new Keyspace(options.Cluster, [.. options.KeyspaceSegments, partition]);
    }

    /// <inheritdoc />
    public ValueTask<string> IssueNonceAsync(CancellationToken cancellationToken) =>
        throw CreateNotPartitionedException();

    /// <inheritdoc />
    public ValueTask<DPoPNonceValidationResult> ValidateNonceAsync(
        string? nonce,
        CancellationToken cancellationToken
    ) => throw CreateNotPartitionedException();

    /// <inheritdoc />
    public async ValueTask<string> IssueNonceAsync(
        string partition,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(partition);

        var nonce = CreateNonce();
        var keyspace = CreateKeyspace(partition);
        var key = CoordinationKeys.Create(keyspace, Purpose, nonce);

        // A conflict is a live record for this value, which validates just the same.
        var lifetime = RecordLifetime.ForTimeToLive(NonceLifetime);
        await Records.CreateAsync(key, Marker, lifetime, null, cancellationToken);

        return nonce;
    }

    /// <inheritdoc />
    public async ValueTask<DPoPNonceValidationResult> ValidateNonceAsync(
        string partition,
        string? nonce,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(partition);

        if (!string.IsNullOrEmpty(nonce))
        {
            var keyspace = CreateKeyspace(partition);
            var key = CoordinationKeys.Create(keyspace, Purpose, nonce);
            var record = await Records.ReadAsync(key, null, cancellationToken);
            if (record is not null)
                return DPoPNonceValidationResult.Success(null);
        }

        var nextNonce = await IssueNonceAsync(partition, cancellationToken);
        return DPoPNonceValidationResult.Fail(nextNonce);
    }
}
