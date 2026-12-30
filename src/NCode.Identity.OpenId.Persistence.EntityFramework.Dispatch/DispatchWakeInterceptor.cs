// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch.Entities;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch;

/// <summary>
/// Tells the drainers of the cell that jobs were committed: a save that inserts <c>DispatchJobs</c> rows publishes a
/// wake through the <see cref="IDispatchCoordinator"/> once the transaction commits, on a token of its own that only
/// <see cref="PostCommitWork.Timeout"/> cancels. A save that fails, or one that inserts no job, publishes nothing, and
/// a wake that is lost delays a job by one poll interval.
/// </summary>
/// <remarks>
/// A save that runs synchronously publishes no wake, because publishing is asynchronous and the host saves
/// asynchronously. The interceptor is a singleton that holds only a table keyed by context, which records the pending
/// saves that insert jobs, and it forgets each once the save ends.
/// </remarks>
// See ADR-1558.
internal sealed class DispatchWakeInterceptor(
    IEnumerable<IDispatchCoordinator> coordinators,
    TimeProvider timeProvider
) : SaveChangesInterceptor, IOpenIdSaveChangesInterceptor
{
    /// <summary>
    /// Gets the coordinator that tells the drainers, or <see langword="null"/> when none is registered.
    /// </summary>
    private IDispatchCoordinator? Coordinator { get; } = coordinators.LastOrDefault();

    /// <summary>
    /// Gets the clock that bounds the publication.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the contexts whose pending save inserts jobs.
    /// </summary>
    private ConditionalWeakTable<DbContext, object> Inserting { get; } = new();

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result
    )
    {
        Mark(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default
    )
    {
        Mark(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    /// <inheritdoc />
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Unmark(eventData.Context);
        return base.SavedChanges(eventData, result);
    }

    /// <inheritdoc />
    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default
    )
    {
        if (Unmark(eventData.Context) && Coordinator is { } coordinator)
        {
            await PostCommitWork.RunAsync(TimeProvider, PublishAsync, coordinator);
        }

        return await base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    /// <inheritdoc />
    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        Unmark(eventData.Context);
        base.SaveChangesFailed(eventData);
    }

    /// <inheritdoc />
    public override Task SaveChangesFailedAsync(
        DbContextErrorEventData eventData,
        CancellationToken cancellationToken = default
    )
    {
        Unmark(eventData.Context);
        return base.SaveChangesFailedAsync(eventData, cancellationToken);
    }

    /// <summary>
    /// Publishes the wake that follows a commit.
    /// </summary>
    /// <param name="coordinator">The coordinator that tells the drainers.</param>
    /// <param name="cancellationToken">The token that bounds the publication.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private static ValueTask PublishAsync(
        IDispatchCoordinator coordinator,
        CancellationToken cancellationToken
    ) => coordinator.PublishWakeAsync(cancellationToken);

    /// <summary>
    /// Remembers that the pending save of a context inserts jobs.
    /// </summary>
    /// <param name="context">The context that is saving.</param>
    private void Mark(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var entries = context.ChangeTracker.Entries<DispatchJobEntity>();
        if (entries.Any(entry => entry.State == EntityState.Added))
        {
            Inserting.AddOrUpdate(context, this);
        }
    }

    /// <summary>
    /// Forgets the pending save of a context.
    /// </summary>
    /// <param name="context">The context that saved.</param>
    /// <returns><see langword="true"/> when the save inserted jobs; otherwise, <see langword="false"/>.</returns>
    private bool Unmark(DbContext? context) => context is not null && Inserting.Remove(context);
}
