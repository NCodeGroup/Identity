// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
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

    // Cached per kind's job type: the closed IDispatchJobHandler<> service type to resolve and the delegate that
    // invokes it. Handler instances are resolved per attempt from a fresh scope so scoped dependencies bind correctly.
    private static ConcurrentDictionary<Type, JobHandlerBinding> BindingCache { get; } = new();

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

    // Runs every registered handler of the job, on a token its kind's timeout cancels, and returns the first failure,
    // or null when none failed.
    private async ValueTask<Exception?> InvokeHandlersAsync(
        DispatchWorkItem item,
        CancellationToken stoppingToken
    )
    {
        var binding = GetBinding(item.Kind.JobType);

        await using var scope = ServiceScopeFactory.CreateAsyncScope();
        var handlers = scope
            .ServiceProvider.GetServices(binding.ServiceType)
            .OfType<object>()
            .ToList();

        if (handlers.Count == 0)
        {
            Logger.NoJobHandlerRegistered(binding.ServiceType.Name, item.Kind.Name);
            return null;
        }

        var context = new DispatchContext
        {
            DispatchId = item.DispatchId,
            Attempt = item.Attempt,
            MaxAttempts = item.Options.MaxAttempts,
        };

        using var attemptSource = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        attemptSource.CancelAfter(item.Kind.Options.Timeout);
        var attemptToken = attemptSource.Token;

        Exception? failure = null;
        foreach (var handler in handlers)
        {
            try
            {
                await binding.Invoker(handler, item.Job, context, attemptToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // A handler's own timeout fails the attempt like any other failure; only the host stopping ends the
                // job.
                failure ??= exception;
            }
        }

        return failure;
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

    private static JobHandlerBinding GetBinding(Type jobType) =>
        BindingCache.GetOrAdd(
            jobType,
            static type =>
            {
                var serviceType = typeof(IDispatchJobHandler<>).MakeGenericType(type);
                var method =
                    serviceType.GetMethod(nameof(IDispatchJobHandler<IDispatchJob>.HandleAsync))
                    ?? throw new InvalidOperationException(
                        $"The handler type '{serviceType}' does not declare a HandleAsync method."
                    );

                JobHandlerInvoker invoker = (handler, job, context, cancellationToken) =>
                    (ValueTask)(
                        method.Invoke(handler, [job, context, cancellationToken])
                        ?? throw new InvalidOperationException(
                            "The dispatch handler returned a null result."
                        )
                    );

                return new JobHandlerBinding(serviceType, invoker);
            }
        );

    private sealed record JobHandlerBinding(Type ServiceType, JobHandlerInvoker Invoker);
}
