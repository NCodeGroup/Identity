// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Identity.Dispatch.Logging;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.Dispatch.Outbox;

/// <summary>
/// Deletes the delivered jobs older than <see cref="DispatchDrainOptions.DeliveredRetention"/> every
/// <see cref="DispatchDrainOptions.PruneInterval"/>, in batches of <see cref="BatchSize"/> jobs, each its own unit of
/// work, repeating while a batch is full. One replica of the cell runs each interval's pass, the one whose
/// <see cref="IDispatchCoordinator"/> claims the interval's window. A pass that fails is logged and run again at the
/// next interval.
/// </summary>
// See ADR-1558.
internal sealed class OutboxDeliveredPruneService(
    IStoreManagerFactory storeManagerFactory,
    IDispatchCoordinator coordinator,
    IOptions<DispatchDrainOptions> optionsAccessor,
    TimeProvider timeProvider,
    ILogger<OutboxDeliveredPruneService> logger
) : BackgroundService
{
    /// <summary>
    /// The name of the pass, which names the claim of each interval's window.
    /// </summary>
    internal const string PassName = "dispatch-delivered-prune";

    /// <summary>
    /// The number of delivered jobs deleted in one unit of work.
    /// </summary>
    internal const int BatchSize = 500;

    /// <summary>
    /// Gets the factory of the units of work that delete the jobs.
    /// </summary>
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    /// <summary>
    /// Gets the coordinator that gives each interval's pass to one node.
    /// </summary>
    private IDispatchCoordinator Coordinator { get; } = coordinator;

    /// <summary>
    /// Gets the options of the drain.
    /// </summary>
    private DispatchDrainOptions Options { get; } = optionsAccessor.Value;

    /// <summary>
    /// Gets the clock that times the interval and names its window.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger.
    /// </summary>
    private ILogger<OutboxDeliveredPruneService> Logger { get; } = logger;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Options.Enabled)
        {
            return;
        }

        try
        {
            using var timer = new PeriodicTimer(Options.PruneInterval, TimeProvider);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected on shutdown.
        }
    }

    /// <summary>
    /// Runs one pass, when this node claims the interval's window. A pass that fails is logged and run again at the
    /// next interval.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    internal async ValueTask RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            var now = TimeProvider.GetUtcNow();
            var claimed = await Coordinator.TryClaimPassAsync(
                PassName,
                Options.PruneInterval,
                now,
                cancellationToken
            );
            if (!claimed)
            {
                return;
            }

            var total = 0;
            int deleted;
            do
            {
                deleted = await PruneBatchAsync(cancellationToken);
                total += deleted;
            } while (deleted == BatchSize);

            if (total > 0)
            {
                Logger.OutboxDeliveredPruned(total, Options.DeliveredRetention);
            }
        }
        // A timeout throws OperationCanceledException with the token untouched; only a cancelled token is shutdown.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.OutboxPruneFailed(exception);
        }
    }

    /// <summary>
    /// Deletes one batch of the delivered jobs past the retention in its own unit of work.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the number of jobs
    /// deleted.</returns>
    private async ValueTask<int> PruneBatchAsync(CancellationToken cancellationToken)
    {
        await using var unitOfWork = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = unitOfWork.GetStore<IDispatchJobStore>();
        return await store.PruneDeliveredAsync(
            Options.DeliveredRetention,
            BatchSize,
            cancellationToken
        );
    }
}
