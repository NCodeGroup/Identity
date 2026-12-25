// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Buffers;
using NCode.Coordination;

namespace NCode.Identity.OpenId.Coordination;

/// <summary>
/// Publishes change notifications through the coordination provider's notification service, with the message encoded as
/// UTF-8.
/// </summary>
// See ADR-1205.
internal sealed class ChangeNotifier(
    INotificationService notificationService,
    ChangeNotificationTopics topics
) : IChangeNotifier
{
    private INotificationService NotificationService { get; } = notificationService;
    private ChangeNotificationTopics Topics { get; } = topics;

    /// <inheritdoc />
    public ValueTask PublishAsync(string topic, string message, CancellationToken cancellationToken)
    {
        var key = Topics.ForTopic(topic);
        var payload = SecureEncoding.UTF8.GetBytes(message);
        return NotificationService.PublishAsync(key, payload, options: null, cancellationToken);
    }
}
