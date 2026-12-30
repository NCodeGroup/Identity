// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Identity.Dispatch.Logging;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.Dispatch.Outbox;

/// <summary>
/// Releases the claims that a node held on dispatch jobs as soon as the coordinator reports that the node left the
/// cell, so another drainer claims the jobs at once instead of after the claims' expiry. A watch that fails is opened
/// again after the poll interval, and a claim it could not release expires on its own.
/// </summary>
// See ADR-1558.
[SuppressMessage(
    "Design",
    "NCID0003",
    Justification = "The release follows a departure and is recorded on its own bounded token, so the method that records it takes no token (ADR-1351)."
)]
internal sealed class OutboxClaimReleaser(
    IDispatchCoordinator coordinator,
    IStoreManagerFactory storeManagerFactory,
    IOptions<DispatchDrainOptions> optionsAccessor,
    TimeProvider timeProvider,
    ILogger<OutboxClaimReleaser> logger
) : BackgroundService
{
    /// <summary>
    /// Gets the coordinator that reports the nodes that left.
    /// </summary>
    private IDispatchCoordinator Coordinator { get; } = coordinator;

    /// <summary>
    /// Gets the factory of the units of work that release the claims.
    /// </summary>
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    /// <summary>
    /// Gets the options of the drain.
    /// </summary>
    private DispatchDrainOptions Options { get; } = optionsAccessor.Value;

    /// <summary>
    /// Gets the clock that times the back-off before the watch is opened again and bounds each release.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger.
    /// </summary>
    private ILogger<OutboxClaimReleaser> Logger { get; } = logger;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Options.Enabled)
        {
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await WatchAsync(stoppingToken);

                // The watch is opened again after a back-off of one poll interval, so a failing provider is not retried
                // in a tight loop; it is no periodic work.
                await Task.Delay(Options.PollInterval, TimeProvider, stoppingToken);
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // The release ends with the host; the claims it did not release expire.
        }
    }

    /// <summary>
    /// Releases the claims of each node the coordinator reports as departed, until the watch ends or fails.
    /// </summary>
    /// <param name="stoppingToken">The token that signals the host is stopping.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    internal async ValueTask WatchAsync(CancellationToken stoppingToken)
    {
        try
        {
            var departures = Coordinator.WatchDeparturesAsync(stoppingToken);
            await foreach (var owner in departures.WithCancellation(stoppingToken))
            {
                await ReleaseAsync(owner);
            }
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            Logger.OutboxDepartureWatchFailed(exception);
        }
    }

    /// <summary>
    /// Releases the claims of one departed owner in a unit of work of its own, on a token that only
    /// <see cref="PostCommitWork.Timeout"/> cancels, and logs a failure instead of throwing it.
    /// </summary>
    /// <param name="owner">The claim owner of the node that left.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private async ValueTask ReleaseAsync(string owner)
    {
        try
        {
            await PostCommitWork.RunAsync(TimeProvider, WriteAsync, owner);
        }
        catch (Exception exception)
        {
            Logger.OutboxClaimsNotReleased(exception);
        }
    }

    /// <summary>
    /// Releases the claims of an owner and logs how many it released.
    /// </summary>
    /// <param name="owner">The claim owner of the node that left.</param>
    /// <param name="cancellationToken">The token that bounds the write.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private async ValueTask WriteAsync(string owner, CancellationToken cancellationToken)
    {
        await using var unitOfWork = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = unitOfWork.GetStore<IDispatchJobStore>();
        var count = await store.ReleaseOwnerAsync(owner, cancellationToken);
        if (count > 0)
        {
            Logger.OutboxClaimsReleased(count);
        }
    }
}
