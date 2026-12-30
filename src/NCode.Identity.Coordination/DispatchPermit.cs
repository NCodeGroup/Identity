// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using NCode.Coordination;
using NCode.Identity.Persistence;

namespace NCode.Identity.Coordination;

/// <summary>
/// Holds one slot of the semaphores that bound the concurrent deliveries of dispatch jobs, and gives it back when the
/// delivery ends. The slot is bound to the host's session, so it also ends with the node.
/// </summary>
// See ADR-1558.
internal sealed class DispatchPermit(
    ISemaphoreService semaphores,
    SemaphoreGrant grant,
    ConcurrentDictionary<CoordinationKey, byte> held,
    TimeProvider timeProvider
) : IAsyncDisposable
{
    /// <summary>
    /// Gets the semaphore primitive the slot is released to.
    /// </summary>
    private ISemaphoreService Semaphores { get; } = semaphores;

    /// <summary>
    /// Gets the grant of the slot.
    /// </summary>
    private SemaphoreGrant Grant { get; } = grant;

    /// <summary>
    /// Gets the slots that deliveries of this node hold, which the permit leaves once it ends.
    /// </summary>
    private ConcurrentDictionary<CoordinationKey, byte> Held { get; } = held;

    /// <summary>
    /// Gets the clock that bounds the release.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            await PostCommitWork.RunAsync(TimeProvider, ReleaseAsync, this);
        }
        finally
        {
            // A slot that could not be released ends with the session, and the delivery that held it is over.
            Held.TryRemove(Grant.Resource, out _);
        }
    }

    /// <summary>
    /// Releases the slot on a token that only <see cref="PostCommitWork.Timeout"/> cancels.
    /// </summary>
    /// <param name="permit">The permit that holds the slot.</param>
    /// <param name="cancellationToken">The token that bounds the release.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private static async ValueTask ReleaseAsync(
        DispatchPermit permit,
        CancellationToken cancellationToken
    ) => await permit.Semaphores.ReleaseAsync(permit.Grant, null, cancellationToken);
}
