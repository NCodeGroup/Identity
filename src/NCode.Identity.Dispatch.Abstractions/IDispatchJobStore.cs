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
}
