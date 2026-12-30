// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Identity.Dispatch.Logging;
using NCode.Identity.Dispatch.Options;

namespace NCode.Identity.Dispatch.InProcess;

/// <summary>
/// Drains the <see cref="InProcessJobQueue"/> with <c>MaxConcurrentJobs</c> consumers, each running one job at a time,
/// and executes the <see cref="IDispatchJobHandler{TJob}"/>s of each job's kind in its own service scope, each attempt
/// bounded by its kind's timeout, retrying failed attempts with exponential back-off up to the per-job attempt limit.
/// </summary>
// See ADR-1242 and ADR-1558.
internal sealed class JobDispatchWorker(
    InProcessJobQueue queue,
    IServiceScopeFactory serviceScopeFactory,
    IOptions<InProcessJobDispatcherOptions> optionsAccessor,
    ILogger<JobDispatchWorker> logger
) : BackgroundService
{
    private InProcessJobQueue Queue { get; } = queue;
    private IServiceScopeFactory ServiceScopeFactory { get; } = serviceScopeFactory;
    private IOptions<InProcessJobDispatcherOptions> OptionsAccessor { get; } = optionsAccessor;
    private ILogger<JobDispatchWorker> Logger { get; } = logger;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Each consumer runs one job at a time, so a job that waits holds one consumer while the others drain the
        // queue.
        var consumers = new Task[OptionsAccessor.Value.MaxConcurrentJobs];
        for (var index = 0; index < consumers.Length; index++)
        {
            consumers[index] = ConsumeAsync(stoppingToken).AsTask();
        }

        await Task.WhenAll(consumers);
    }

    // The consumers are tasks because Task.WhenAll awaits them together.
    private async ValueTask ConsumeAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var item in Queue.Reader.ReadAllAsync(stoppingToken))
            {
                await ProcessAsync(item, stoppingToken);
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // The queue and its in-flight jobs end with the host.
        }
    }

    private async ValueTask ProcessAsync(DispatchWorkItem item, CancellationToken stoppingToken)
    {
        Exception? failure;
        try
        {
            failure = await InvokeHandlersAsync(item, stoppingToken);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            // A handler that cannot be resolved fails the attempt, so one job cannot end the consumer that runs it.
            failure = exception;
        }

        if (failure is not null)
        {
            Reschedule(item, failure, stoppingToken);
        }
    }

    // Runs every registered handler of the job in a fresh scope and returns the first failure, or null when none failed.
    private async ValueTask<Exception?> InvokeHandlersAsync(
        DispatchWorkItem item,
        CancellationToken stoppingToken
    )
    {
        await using var scope = ServiceScopeFactory.CreateAsyncScope();

        var context = new DispatchContext
        {
            DispatchId = item.DispatchId,
            Attempt = item.Attempt,
            MaxAttempts = item.Options.MaxAttempts,
        };

        return await DispatchJobHandlers.RunAsync(
            scope.ServiceProvider,
            item.Kind,
            item.Job,
            context,
            Logger,
            stoppingToken
        );
    }

    // Schedules a retry with exponential back-off, or abandons the job once its attempts are exhausted.
    private void Reschedule(
        DispatchWorkItem item,
        Exception exception,
        CancellationToken stoppingToken
    )
    {
        var kindName = item.Kind.Name;

        if (item.Attempt >= item.Options.MaxAttempts)
        {
            Logger.JobAttemptsExhausted(
                kindName,
                item.Attempt,
                item.Options.MaxAttempts,
                exception
            );
            return;
        }

        Logger.JobHandlerFailed(kindName, item.Attempt, item.Options.MaxAttempts, exception);

        var backoff = ComputeBackoff(item.Options, item.Attempt);
        var next = item with { Attempt = item.Attempt + 1 };
        _ = Queue.EnqueueAfterAsync(next, backoff, stoppingToken).AsTask();
    }

    private static TimeSpan ComputeBackoff(DispatchOptions options, int attempt)
    {
        var factor = Math.Pow(options.BackoffFactor, attempt - 1);
        var ticks = options.InitialBackoff.Ticks * factor;
        if (ticks >= options.MaxBackoff.Ticks)
            return options.MaxBackoff;

        return TimeSpan.FromTicks((long)ticks);
    }
}
