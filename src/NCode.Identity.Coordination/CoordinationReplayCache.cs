// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Jose.Replay;

namespace NCode.Identity.Coordination;

/// <summary>
/// Provides the <see cref="IReplayCache"/> implementation over the coordination occurrence primitive, so a value
/// presented twice is detected by every node that shares the provider. The occurrence tells exactly one of any number
/// of concurrent presentations of a value that it was recorded, and it fails closed: when the provider cannot answer,
/// it throws and the value is refused. A partition is the last segment of the keyspace, so a value recorded in one
/// partition, such as a tenant's, is not seen by another. The overload without a partition records in the host's
/// keyspace itself.
/// </summary>
internal sealed class CoordinationReplayCache(
    IOccurrenceService occurrences,
    IOptions<CoordinationHostOptions> hostOptions,
    TimeProvider timeProvider
) : IReplayCache
{
    private const string Purpose = "replay";

    private IOccurrenceService Occurrences { get; } = occurrences;

    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;

    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public ValueTask<bool> TryAddAsync(
        string key,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(key);

        var options = HostOptions.Value;
        var keyspace = new Keyspace(options.Cluster, [.. options.KeyspaceSegments]);
        return TryRecordAsync(keyspace, key, expiresAt, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<bool> TryAddAsync(
        string partition,
        string key,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(partition);
        ArgumentNullException.ThrowIfNull(key);

        var options = HostOptions.Value;
        var keyspace = new Keyspace(options.Cluster, [.. options.KeyspaceSegments, partition]);
        return TryRecordAsync(keyspace, key, expiresAt, cancellationToken);
    }

    private async ValueTask<bool> TryRecordAsync(
        Keyspace keyspace,
        string key,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken
    )
    {
        // A value already past its expiry is refused rather than recorded for no time at all.
        var now = TimeProvider.GetUtcNow();
        if (expiresAt <= now)
            return false;

        // A value without an expiry is recorded for the longest time to live a provider keeps.
        var duration = expiresAt - now;
        if (duration > TimeToLive.MaxDuration)
            duration = TimeToLive.MaxDuration;

        var timeToLive = new TimeToLive(duration);
        var recordKey = CoordinationKeys.Create(keyspace, Purpose, key);
        var status = await Occurrences.TryRecordAsync(
            recordKey,
            timeToLive,
            null,
            cancellationToken
        );
        return status == OccurrenceStatus.Recorded;
    }
}
