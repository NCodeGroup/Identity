// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Hosting;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.Dispatch.InProcess;

/// <summary>
/// Provides the default, in-process, self-scheduling implementation of <see cref="IJobDispatcher"/>. Each dispatched
/// job runs by its registered <see cref="DispatchJobKind"/>, under the kind's timeout, and a job whose type no kind
/// names is refused. Dispatched jobs are buffered in an in-memory queue and executed by background workers, up to the
/// configured number at once across every kind, with retry and back-off, surviving transient handler failures but not a
/// process crash; a kind's concurrency descriptor is left to a dispatcher that drains a shared store. Replace this
/// adapter (register a different <see cref="IJobDispatcher"/> before calling <c>AddInProcessJobDispatcher</c>) with a
/// durable or distributed backend when at-least-once delivery across restarts is required.
/// </summary>
// See ADR-1242 and ADR-1558.
internal sealed class DefaultInProcessJobDispatcher(
    InProcessJobQueue queue,
    IDispatchJobKindRegistry kindRegistry,
    IHostApplicationLifetime applicationLifetime
) : IJobDispatcher
{
    private InProcessJobQueue Queue { get; } = queue;

    /// <summary>
    /// Gets the registry that finds the kind of each dispatched job.
    /// </summary>
    private IDispatchJobKindRegistry KindRegistry { get; } = kindRegistry;

    private IHostApplicationLifetime ApplicationLifetime { get; } = applicationLifetime;

    /// <inheritdoc />
    public ValueTask DispatchAsync<TJob>(
        TJob job,
        DispatchOptions? options = null,
        CancellationToken cancellationToken = default
    )
        where TJob : class, IDispatchJob
    {
        var item = CreateWorkItem(job, options);
        Schedule(item);

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask DispatchAsync<TJob>(
        IStoreManager unitOfWork,
        TJob job,
        DispatchOptions? options,
        CancellationToken cancellationToken
    )
        where TJob : class, IDispatchJob
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);

        // The job is refused now, while the caller can still roll back, and queued only once its change commits.
        var item = CreateWorkItem(job, options);
        unitOfWork.OnSaved(() => Schedule(item));

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Creates the work item of a dispatched job, its first attempt under the job's registered kind.
    /// </summary>
    /// <param name="job">The job to dispatch.</param>
    /// <param name="options">The options of the dispatch, or <see langword="null"/> for
    /// <see cref="DispatchOptions.Default"/>.</param>
    /// <returns>The work item to queue.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="job"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Thrown when no kind is registered for the job's type.</exception>
    private DispatchWorkItem CreateWorkItem(IDispatchJob job, DispatchOptions? options)
    {
        ArgumentNullException.ThrowIfNull(job);

        var jobType = job.GetType();
        var kind = KindRegistry.GetKind(jobType);
        return new DispatchWorkItem
        {
            DispatchId = Guid.NewGuid(),
            Kind = kind,
            Job = job,
            Options = options ?? DispatchOptions.Default,
            Attempt = 1,
        };
    }

    /// <summary>
    /// Queues a work item: at once, or once its dispatch's <see cref="DispatchOptions.Delay"/> elapses, unless the host
    /// stops first.
    /// </summary>
    /// <param name="item">The work item to queue.</param>
    private void Schedule(DispatchWorkItem item)
    {
        if (item.Options.Delay is { } delay && delay > TimeSpan.Zero)
        {
            // Fire-and-forget: the delayed enqueue is bounded by the application-stopping token.
            _ = Queue
                .EnqueueAfterAsync(item, delay, ApplicationLifetime.ApplicationStopping)
                .AsTask();
        }
        else
        {
            Queue.Enqueue(item);
        }
    }
}
