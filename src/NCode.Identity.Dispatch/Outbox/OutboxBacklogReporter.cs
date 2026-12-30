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
/// Reads the outbox's backlog at the start and then every <see cref="DispatchDrainOptions.MetricsInterval"/> and hands
/// it to <see cref="OutboxMetrics"/>, whose gauges report the pending and parked jobs and the age of the oldest pending
/// job. A read that fails is logged, and the gauges keep their last values until the next one.
/// </summary>
// See ADR-1558.
internal sealed class OutboxBacklogReporter(
    IStoreManagerFactory storeManagerFactory,
    OutboxMetrics metrics,
    IOptions<DispatchDrainOptions> optionsAccessor,
    TimeProvider timeProvider,
    ILogger<OutboxBacklogReporter> logger
) : BackgroundService
{
    /// <summary>
    /// Gets the factory of the units of work that read the backlog.
    /// </summary>
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    /// <summary>
    /// Gets the instruments that report the backlog.
    /// </summary>
    private OutboxMetrics Metrics { get; } = metrics;

    /// <summary>
    /// Gets the options of the drain.
    /// </summary>
    private DispatchDrainOptions Options { get; } = optionsAccessor.Value;

    /// <summary>
    /// Gets the clock that times the interval.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger.
    /// </summary>
    private ILogger<OutboxBacklogReporter> Logger { get; } = logger;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Options.Enabled)
        {
            return;
        }

        try
        {
            using var timer = new PeriodicTimer(Options.MetricsInterval, TimeProvider);
            do
            {
                await SampleAsync(stoppingToken);
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected on shutdown.
        }
    }

    /// <summary>
    /// Reads the backlog once and reports it. A read that fails is logged.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    internal async ValueTask SampleAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var unitOfWork = await StoreManagerFactory.CreateAsync(cancellationToken);
            var store = unitOfWork.GetStore<IDispatchJobStore>();
            var backlog = await store.GetBacklogAsync(cancellationToken);
            Metrics.Report(backlog);
        }
        // A timeout throws OperationCanceledException with the token untouched; only a cancelled token is shutdown.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.OutboxBacklogSampleFailed(exception);
        }
    }
}
