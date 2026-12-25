// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.Bff.Sessions;

namespace NCode.Identity.Bff.Tokens;

/// <summary>
/// Holds the refresh leases of the BFF's sessions in NCode.Coordination, under the segment <c>bff</c> of the host's
/// keyspace: a lease per session and refresh token, and a fence record that admits a holder only while its fencing
/// token is greater than every one the fence has admitted.
/// </summary>
/// <param name="leases">The lease service.</param>
/// <param name="records">The record service that keeps the fences.</param>
/// <param name="hostOptions">The host's coordination options.</param>
// See ADR-1291.
internal sealed class BffRefreshLeases(
    ILeaseService leases,
    IRecordService records,
    IOptions<CoordinationHostOptions> hostOptions
)
{
    /// <summary>
    /// The lease service that grants the refresh leases.
    /// </summary>
    private ILeaseService Leases { get; } = leases;

    /// <summary>
    /// The record service that keeps the fences.
    /// </summary>
    private IRecordService Records { get; } = records;

    /// <summary>
    /// The host's keyspace under the segment <c>bff</c>, from which the lease and fence keys of a session's refresh
    /// token are built.
    /// </summary>
    private Keyspace Keyspace { get; } =
        new(hostOptions.Value.Cluster, [.. hostOptions.Value.KeyspaceSegments, "bff"]);

    /// <summary>
    /// The most times a fence raise tries to create or swap the fence record before it gives up.
    /// </summary>
    private const int MaxFenceAttempts = 3;

    /// <summary>
    /// Wraps a provider failure as the exception that the BFF fails closed with.
    /// </summary>
    /// <param name="exception">The provider's failure.</param>
    /// <returns>The exception to throw.</returns>
    private static BffStoreUnavailableException Unavailable(CoordinationException exception) =>
        new("The BFF refresh lease is unavailable.", exception);

    /// <summary>
    /// Tries to take the refresh lease on a session's refresh token.
    /// </summary>
    /// <param name="storeKey">The session's store key.</param>
    /// <param name="refreshToken">The refresh token the lease guards.</param>
    /// <param name="duration">How long the lease lasts.</param>
    /// <param name="cancellationToken">The token that cancels the operation.</param>
    /// <returns>The won lease, or <c>null</c> when another holder has it.</returns>
    public async ValueTask<BffRefreshHold?> TryAcquireAsync(
        string storeKey,
        string refreshToken,
        TimeSpan duration,
        CancellationToken cancellationToken
    )
    {
        var fingerprint = BffKeyDerivation.Fingerprint(refreshToken);
        var leaseKey = Keyspace.CreateKey("refresh-lease", storeKey, fingerprint);
        var fenceKey = Keyspace.CreateKey("refresh-fence", storeKey, fingerprint);
        var timeToLive = new TimeToLive(duration);
        var terms = LeaseTerms.ForTimeToLive(timeToLive);
        try
        {
            var result = await Leases.TryAcquireAsync(leaseKey, terms, null, cancellationToken);
            return result.IsAcquired
                ? new BffRefreshHold(result.Grant, fenceKey, timeToLive)
                : null;
        }
        catch (CoordinationException exception)
        {
            throw Unavailable(exception);
        }
    }

    /// <summary>
    /// Admits a won lease's holder to present its refresh token: raises the fence to the grant's fencing token, then
    /// renews the grant.
    /// </summary>
    /// <param name="hold">The won lease.</param>
    /// <param name="cancellationToken">The token that cancels the operation.</param>
    /// <returns><c>false</c> when the fence admitted an equal or greater token or the grant passed to
    /// another.</returns>
    public async ValueTask<bool> TryAdmitAsync(
        BffRefreshHold hold,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var raised = await TryRaiseFenceAsync(hold, cancellationToken);

            // a grant that ended before its holder reached the fence may have passed to one that hasn't reached it yet
            return raised
                && await Leases.RenewAsync(hold.Grant, hold.TimeToLive, null, cancellationToken);
        }
        catch (CoordinationException exception)
        {
            throw Unavailable(exception);
        }
    }

    /// <summary>
    /// Creates the hold's fence record, or compare-and-swaps it to the grant's fencing token, retrying a conflict a
    /// bounded number of times.
    /// </summary>
    /// <param name="hold">The won lease.</param>
    /// <param name="cancellationToken">The token that cancels the operation.</param>
    /// <returns><c>true</c> when the fence now holds the grant's fencing token, or <c>false</c> when it already holds
    /// an equal or greater one.</returns>
    /// <exception cref="BffStoreUnavailableException">The fence still conflicted after the last attempt and holds a
    /// lesser token.</exception>
    private async ValueTask<bool> TryRaiseFenceAsync(
        BffRefreshHold hold,
        CancellationToken cancellationToken
    )
    {
        var fencingToken = hold.Grant.FencingToken.Value;
        var value = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(value, fencingToken);

        // the fence outlives every grant that could still reach it, and is never deleted
        var fenceTimeToLive = new TimeToLive(hold.TimeToLive.Duration * 2);
        var lifetime = RecordLifetime.ForTimeToLive(fenceTimeToLive);
        for (var attempt = 0; attempt < MaxFenceAttempts; ++attempt)
        {
            var fence = await Records.ReadAsync(hold.FenceKey, null, cancellationToken);
            if (fence is null)
            {
                var created = await Records.CreateAsync(
                    hold.FenceKey,
                    value,
                    lifetime,
                    null,
                    cancellationToken
                );
                if (created.IsWritten)
                    return true;

                continue;
            }

            var admitted = BinaryPrimitives.ReadInt64BigEndian(fence.Value.Span);
            if (admitted >= fencingToken)
                return false;

            var swapped = await Records.CompareAndSwapAsync(
                hold.FenceKey,
                fence.Revision,
                value,
                lifetime,
                null,
                cancellationToken
            );
            if (swapped.IsWritten)
                return true;
        }

        // a last read tells a fence that a newer holder raised from one that keeps failing
        var last = await Records.ReadAsync(hold.FenceKey, null, cancellationToken);
        if (
            last is not null
            && BinaryPrimitives.ReadInt64BigEndian(last.Value.Span) >= fencingToken
        )
            return false;

        throw new BffStoreUnavailableException("The BFF refresh fence could not be raised.");
    }

    /// <summary>
    /// Releases a won lease by its grant's owner token, which leaves a lease that passed to another holder in place.
    /// </summary>
    /// <param name="hold">The won lease.</param>
    /// <param name="cancellationToken">The token that cancels the operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    public async ValueTask ReleaseAsync(BffRefreshHold hold, CancellationToken cancellationToken)
    {
        try
        {
            await Leases.ReleaseAsync(hold.Grant, null, cancellationToken);
        }
        catch (CoordinationException exception)
        {
            throw Unavailable(exception);
        }
    }
}
