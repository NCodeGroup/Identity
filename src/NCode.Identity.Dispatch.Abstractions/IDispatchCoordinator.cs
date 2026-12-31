// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Provides what a drainer takes from the nodes of its cell to be fast, fair and prompt: a wake when jobs are
/// committed, the departure of a node that held claims, and permits that bound concurrent deliveries. The coordinator
/// holds no job, and the claims in the store decide which node runs a job, so a coordinator that is unavailable costs
/// only speed and fairness.
/// </summary>
/// <remarks>
/// A deployment that coordinates nothing, such as a single node, registers none, and the drainer polls, a departed
/// node's claims expire on their own and every permit is granted.
/// </remarks>
// See ADR-1558.
[PublicAPI]
public interface IDispatchCoordinator
{
    /// <summary>
    /// Gets the name that this node's claims carry as their owner, which <see cref="WatchDeparturesAsync"/> yields when
    /// the node that holds it leaves.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The owner of this node's claims, at most <see cref="DispatchJobClaim.MaxOwnerLength"/>
    /// characters.</returns>
    ValueTask<string> GetClaimOwnerAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Tells the drainers of the cell that jobs were committed. Every failure to tell them is absorbed, a cancellation
    /// included, because a drainer that is not told finds the jobs at its next poll and the committed change must not
    /// fail for it.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    ValueTask PublishWakeAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Yields a <see cref="DispatchWake"/> each time the drainers are told that jobs were committed, and once the
    /// provider reports that this node may have missed a wake. It throws when the provider fails, and the caller opens
    /// it again.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the
    /// enumeration.</param>
    /// <returns>The wakes.</returns>
    IAsyncEnumerable<DispatchWake> WatchWakesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Yields the claim owner of each node that leaves the cell, so the claims it held can be released at once. A node
    /// whose coordination session ended is treated as departed even while it runs, and a job it still runs is delivered
    /// again, because delivery is at least once. It throws when the provider fails, and the caller opens it again.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the
    /// enumeration.</param>
    /// <returns>The owners of the claims whose node left.</returns>
    IAsyncEnumerable<string> WatchDeparturesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Takes a permit to deliver one job, which lasts until it is disposed or the node that holds it leaves.
    /// </summary>
    /// <param name="request">The <see cref="DispatchPermitRequest"/> that names the bound.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The permit, or <see langword="null"/> when the bound is full. It throws when the bound cannot be
    /// decided, such as when the provider is down.</returns>
    ValueTask<IAsyncDisposable?> TryAcquirePermitAsync(
        DispatchPermitRequest request,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Claims the window of a periodic pass, so one node of the cell runs the pass in each interval.
    /// </summary>
    /// <param name="pass">The name of the pass.</param>
    /// <param name="interval">The pass's interval.</param>
    /// <param name="now">The instant the pass runs at.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="true"/> when this node runs the pass; otherwise, <see langword="false"/>. It throws when
    /// the claim cannot be decided, such as when the provider is down.</returns>
    ValueTask<bool> TryClaimPassAsync(
        string pass,
        TimeSpan interval,
        DateTimeOffset now,
        CancellationToken cancellationToken
    );
}
