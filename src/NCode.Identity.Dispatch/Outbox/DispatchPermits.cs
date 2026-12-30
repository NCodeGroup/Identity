// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using NCode.Identity.Dispatch.Logging;

namespace NCode.Identity.Dispatch.Outbox;

/// <summary>
/// Holds the permits one job's delivery took, and releases them together once the delivery ends. A permit that cannot
/// be released is logged, because it ends with its node's session.
/// </summary>
// See ADR-1558.
internal sealed class DispatchPermits(ILogger logger) : IAsyncDisposable
{
    /// <summary>
    /// Gets the logger.
    /// </summary>
    private ILogger Logger { get; } = logger;

    /// <summary>
    /// Gets the permits the job holds.
    /// </summary>
    private List<IAsyncDisposable> Held { get; } = [];

    /// <summary>
    /// Adds a permit to release with the others.
    /// </summary>
    /// <param name="permit">The permit a coordinator granted.</param>
    public void Add(IAsyncDisposable permit) => Held.Add(permit);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var permit in Held)
        {
            try
            {
                await permit.DisposeAsync();
            }
            catch (Exception exception)
            {
                Logger.OutboxPermitNotReleased(exception);
            }
        }

        Held.Clear();
    }
}
