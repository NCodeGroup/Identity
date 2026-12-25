// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Coordination;

/// <summary>
/// Handles the change notifications published on one topic. Every node of the cluster receives each notification, the
/// node that made the change included, so handling one must be idempotent. A notification names what changed and never
/// carries the changed data: the node reads the committed state again.
/// </summary>
// See ADR-1205.
public interface IChangeNotificationHandler
{
    /// <summary>
    /// Gets the name of the topic whose notifications this handler receives.
    /// </summary>
    string Topic { get; }

    /// <summary>
    /// Handles one notification published on the topic.
    /// </summary>
    /// <param name="message">The message of the notification, which names what changed.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that stops the handling.</param>
    /// <returns>A <see cref="ValueTask"/> that completes once the notification has been handled.</returns>
    ValueTask HandleAsync(string message, CancellationToken cancellationToken);

    /// <summary>
    /// Handles the signal that this node may have missed notifications on the topic, which it receives when its
    /// subscription starts and whenever the provider cannot tell which notifications it missed. The handler reads again
    /// whatever a missed notification would have told it to read.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that stops the handling.</param>
    /// <returns>A <see cref="ValueTask"/> that completes once the signal has been handled.</returns>
    ValueTask HandleResyncAsync(CancellationToken cancellationToken);
}
