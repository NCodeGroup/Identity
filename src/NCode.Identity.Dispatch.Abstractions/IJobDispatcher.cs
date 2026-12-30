// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.Dispatch;

/// <summary>
/// The adapter port for scheduling background jobs for out-of-band, at-least-once execution. It decouples the code that
/// produces work from the strategy that runs it: the default adapter is an in-process, self-scheduling worker, and a
/// deployment can replace it wholesale with a durable or distributed backend (a transactional outbox, a message broker
/// such as RabbitMQ, or a scheduling cluster such as Quartz) by registering its own implementation, without any change
/// to the producers or the <see cref="IDispatchJobHandler{TJob}"/> handlers. A job's type is a registered
/// <see cref="DispatchJobKind"/>, and a job whose type no kind names is refused. A producer whose change is in the
/// database dispatches in its change's unit of work, so the job commits with the change or not at all.
/// </summary>
// See ADR-1242 and ADR-1558.
[PublicAPI]
public interface IJobDispatcher
{
    /// <summary>
    /// Schedules a job for background execution by its registered <see cref="IDispatchJobHandler{TJob}"/>. The call
    /// returns once the job has been accepted by the dispatcher; the job then runs out of band, honoring the supplied
    /// scheduling and retry <paramref name="options"/>.
    /// </summary>
    /// <param name="job">The job to schedule.</param>
    /// <param name="options">
    /// The <see cref="DispatchOptions"/> describing how to schedule and retry the job, or <c>null</c> to use
    /// <see cref="DispatchOptions.Default"/>.
    /// </param>
    /// <param name="cancellationToken">
    /// The <see cref="CancellationToken"/> that may be used to cancel the enqueue operation (not the eventual
    /// background execution).
    /// </param>
    /// <typeparam name="TJob">The type of job being scheduled.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous enqueue operation.</returns>
    [SuppressMessage(
        "ApiDesign",
        "RS0027",
        Justification = "The overload that enlists in a unit of work takes every argument, so a caller of this one names only the job; the family is pre-release and keeps no binary compatibility (ADR-1025)."
    )]
    ValueTask DispatchAsync<TJob>(
        TJob job,
        DispatchOptions? options = null,
        CancellationToken cancellationToken = default
    )
        where TJob : class, IDispatchJob;

    /// <summary>
    /// Schedules a job in the unit of work of the change it follows, so it runs only once
    /// <see cref="IStoreManager.SaveChangesAsync"/> of <paramref name="unitOfWork"/> commits the change, and never when
    /// the change does not commit. A durable adapter adds the job to the unit of work's
    /// <see cref="IDispatchJobStore"/>, so the change and the job commit together; the in-process adapter queues the
    /// job once the save commits.
    /// </summary>
    /// <param name="unitOfWork">The <see cref="IStoreManager"/> that holds the change the job follows.</param>
    /// <param name="job">The job to schedule.</param>
    /// <param name="options">
    /// The <see cref="DispatchOptions"/> describing how to schedule and retry the job, or <c>null</c> to use
    /// <see cref="DispatchOptions.Default"/>.
    /// </param>
    /// <param name="cancellationToken">
    /// The <see cref="CancellationToken"/> that may be used to cancel the enlistment (not the eventual background
    /// execution).
    /// </param>
    /// <typeparam name="TJob">The type of job being scheduled.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous enlistment.</returns>
    /// <exception cref="InvalidOperationException">Thrown when no <see cref="DispatchJobKind"/> is registered for the
    /// type of <paramref name="job"/>.</exception>
    ValueTask DispatchAsync<TJob>(
        IStoreManager unitOfWork,
        TJob job,
        DispatchOptions? options,
        CancellationToken cancellationToken
    )
        where TJob : class, IDispatchJob;
}
