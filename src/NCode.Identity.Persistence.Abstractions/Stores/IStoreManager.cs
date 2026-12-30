// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Persistence.Stores;

/// <summary>
/// Provides an abstraction for the unit-of-work pattern.
/// </summary>
[PublicAPI]
public interface IStoreManager : IStoreProvider, IAsyncDisposable
{
    /// <summary>
    /// Saves all changes made in this unit-of-work instance to the database. Relational databases may use transactions
    /// to ensure the consistency of the persisted data.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    ValueTask SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Registers a callback that runs once, right after the next call to <see cref="SaveChangesAsync"/> commits. A save
    /// that throws runs none of the registered callbacks and keeps them for the save that commits, and a unit of work
    /// disposed before it commits drops them. Each callback runs in the order it was registered, and a callback that
    /// throws neither fails the save, whose change is already committed, nor keeps the callbacks after it from running:
    /// the unit of work reports its failure, such as in a log.
    /// </summary>
    /// <param name="callback">The callback to run after the commit.</param>
    void OnSaved(Action callback);
}
