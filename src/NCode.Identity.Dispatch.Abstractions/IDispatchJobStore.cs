// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Provides the store of dispatched jobs, which a durable dispatcher takes from the caller's
/// <see cref="IStoreManager"/> with <see cref="IStoreProvider.GetStore{TStore}"/>, so a job is written in the unit of
/// work of the change it follows and commits with it, or not at all.
/// </summary>
// See ADR-1558.
[PublicAPI]
public interface IDispatchJobStore : IStore
{
    /// <summary>
    /// Adds a pending job to the unit of work, whose <see cref="IStoreManager.SaveChangesAsync"/> commits it together
    /// with the change it follows.
    /// </summary>
    /// <param name="job">The job to add, its payload already protected.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    ValueTask AddAsync(DispatchJobRecord job, CancellationToken cancellationToken);

    /// <summary>
    /// Claims pending, due jobs of the claim's kinds whose claim is absent or expired, oldest due first, skipping rows
    /// that another drainer holds, and counts the attempt each claim starts. It runs at once on the store's connection,
    /// outside <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="claim">The <see cref="DispatchJobClaim"/> to make.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The jobs claimed.</returns>
    ValueTask<IReadOnlyList<ClaimedDispatchJob>> ClaimAsync(
        DispatchJobClaim claim,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Marks a claimed job delivered and erases its payload. It runs at once on the store's connection, outside
    /// <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="jobId">The identifier of the job.</param>
    /// <param name="claimToken">The token of the claim that holds the job.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="false"/> when the job no longer holds <paramref name="claimToken"/>; otherwise,
    /// <see langword="true"/>.</returns>
    ValueTask<bool> CompleteAsync(Guid jobId, Guid claimToken, CancellationToken cancellationToken);

    /// <summary>
    /// Returns a claimed job to pending, due after a delay. It runs at once on the store's connection, outside
    /// <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="jobId">The identifier of the job.</param>
    /// <param name="claimToken">The token of the claim that holds the job.</param>
    /// <param name="delay">How long from now, on the database's clock, the next attempt is due.</param>
    /// <param name="failure">Why the attempt failed.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="false"/> when the job no longer holds <paramref name="claimToken"/>; otherwise,
    /// <see langword="true"/>.</returns>
    ValueTask<bool> RetryAsync(
        Guid jobId,
        Guid claimToken,
        TimeSpan delay,
        DispatchJobFailure failure,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Parks a claimed job, which no drainer claims again. It runs at once on the store's connection, outside
    /// <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="jobId">The identifier of the job.</param>
    /// <param name="claimToken">The token of the claim that holds the job.</param>
    /// <param name="failure">Why the job is parked.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="false"/> when the job no longer holds <paramref name="claimToken"/>; otherwise,
    /// <see langword="true"/>.</returns>
    ValueTask<bool> ParkAsync(
        Guid jobId,
        Guid claimToken,
        DispatchJobFailure failure,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Releases the claims that a node owner holds on pending jobs, so another drainer claims them at once instead of
    /// after their expiry. The attempt each claim counted is kept. It runs at once on the store's connection, outside
    /// <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="owner">The owner of the claims, as <see cref="DispatchJobClaim.Owner"/> names it.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The number of claims released.</returns>
    ValueTask<int> ReleaseOwnerAsync(string owner, CancellationToken cancellationToken);

    /// <summary>
    /// Returns a claimed job to pending, due after a delay, without spending the attempt its claim counted, because the
    /// job did not run. It runs at once on the store's connection, outside
    /// <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="jobId">The identifier of the job.</param>
    /// <param name="claimToken">The token of the claim that holds the job.</param>
    /// <param name="delay">How long from now, on the database's clock, the next attempt is due.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="false"/> when the job no longer holds <paramref name="claimToken"/>; otherwise,
    /// <see langword="true"/>.</returns>
    ValueTask<bool> DeferAsync(
        Guid jobId,
        Guid claimToken,
        TimeSpan delay,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Reads the backlog of the outbox: the pending and parked jobs of every owner and the age of the oldest pending
    /// job. It runs at once on the store's connection, outside <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="DispatchBacklog"/>.</returns>
    ValueTask<DispatchBacklog> GetBacklogAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Deletes delivered jobs that were delivered longer ago than a retention, oldest first, up to a limit, skipping
    /// rows that another prune locks. It runs at once on the store's connection, outside
    /// <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="retention">How long a delivered job is kept, on the store's clock.</param>
    /// <param name="limit">The most jobs to delete.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The number of jobs deleted, which equals <paramref name="limit"/> when more may remain.</returns>
    ValueTask<int> PruneDeliveredAsync(
        TimeSpan retention,
        int limit,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Lists parked jobs in the order they were written, without their payloads. It runs at once on the store's
    /// connection, outside <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="page">The <see cref="PageRequest"/> that names the page.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The page of parked jobs.</returns>
    ValueTask<PagedResult<ParkedDispatchJob>> GetParkedPageAsync(
        PageRequest page,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Returns a parked job to pending, due at once, with its attempts reset, so a drainer claims it again, and tells
    /// the drainers that it is due. It runs at once on the store's connection, outside
    /// <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="jobId">The identifier of the job.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="false"/> when no parked job has the identifier; otherwise,
    /// <see langword="true"/>.</returns>
    ValueTask<bool> RetryParkedAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Discards a parked job, which erases its payload with the job. It runs at once on the store's connection, outside
    /// <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="jobId">The identifier of the job.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="false"/> when no parked job has the identifier; otherwise,
    /// <see langword="true"/>.</returns>
    ValueTask<bool> DiscardParkedAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Determines whether a tenant owns a pending job, which a drainer has yet to deliver or park. It runs at once on
    /// the store's connection, outside <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="true"/> when the tenant owns a pending job; otherwise,
    /// <see langword="false"/>.</returns>
    ValueTask<bool> HasPendingAsync(string tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Reads a page of the protected payloads of an owner's jobs that hold one, pending or parked, whose payload starts
    /// with one of the prefixes, in the order of the jobs' identifiers. It runs at once on the store's connection,
    /// outside <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant that owns the jobs, or <see langword="null"/> for the jobs
    /// of the platform.</param>
    /// <param name="payloadPrefixes">The prefixes, all of one length, that a payload starts with.</param>
    /// <param name="page">The <see cref="PageRequest"/> that names the page.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The page of protected payloads.</returns>
    ValueTask<PagedResult<DispatchJobPayload>> GetProtectedPayloadPageAsync(
        string? tenantId,
        IReadOnlyCollection<string> payloadPrefixes,
        PageRequest page,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Replaces the protected payload of a job while the job still holds the payload that was read, so a job that was
    /// delivered since, which keeps no payload, stays without one. It runs at once on the store's connection, outside
    /// <see cref="IStoreManager.SaveChangesAsync"/>.
    /// </summary>
    /// <param name="jobId">The identifier of the job.</param>
    /// <param name="currentPayload">The protected payload that was read.</param>
    /// <param name="protectedPayload">The protected payload that replaces it.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="false"/> when the job no longer holds <paramref name="currentPayload"/>; otherwise,
    /// <see langword="true"/>.</returns>
    ValueTask<bool> UpdateProtectedPayloadAsync(
        Guid jobId,
        string currentPayload,
        string protectedPayload,
        CancellationToken cancellationToken
    );
}
