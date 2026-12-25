// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Coordination;

/// <summary>
/// Publishes a change notification to every node of the cluster, so that each reads the committed state again.
/// </summary>
// See ADR-1205.
internal interface IChangeNotifier
{
    /// <summary>
    /// Publishes a notification on a topic.
    /// </summary>
    /// <param name="topic">The name of the topic, which the handlers of the change name too.</param>
    /// <param name="message">The message, which names what changed and never carries the changed data.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that stops the publishing.</param>
    /// <returns>A <see cref="ValueTask"/> that completes once the provider has accepted the notification.</returns>
    ValueTask PublishAsync(string topic, string message, CancellationToken cancellationToken);
}
