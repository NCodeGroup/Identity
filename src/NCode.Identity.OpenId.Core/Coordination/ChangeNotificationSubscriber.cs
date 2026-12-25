// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.OpenId.Logging;

namespace NCode.Identity.OpenId.Coordination;

/// <summary>
/// Subscribes this node to the topic of every registered <see cref="IChangeNotificationHandler"/> and hands each
/// notification to the handlers of its topic, one at a time and in the order the topic carries them. A resync, which
/// the provider sends first on every subscription and whenever this node may have missed notifications, tells each
/// handler of the topic to read again what it holds. A handler failure is logged and never ends the subscription. A
/// subscription the provider ends with a failure is opened again after <see cref="RetryDelay"/>, and starts with a
/// resync.
/// </summary>
// See ADR-1205.
internal sealed class ChangeNotificationSubscriber(
    INotificationService notificationService,
    ChangeNotificationTopics topics,
    IEnumerable<IChangeNotificationHandler> handlers,
    TimeProvider timeProvider,
    ILogger<ChangeNotificationSubscriber> logger
) : BackgroundService
{
    private INotificationService NotificationService { get; } = notificationService;
    private ChangeNotificationTopics Topics { get; } = topics;
    private IReadOnlyList<IChangeNotificationHandler> Handlers { get; } = [.. handlers];
    private TimeProvider TimeProvider { get; } = timeProvider;
    private ILogger<ChangeNotificationSubscriber> Logger { get; } = logger;

    /// <summary>
    /// Gets the delay before a subscription that failed is opened again.
    /// </summary>
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var topicNames = Handlers.Select(handler => handler.Topic).Distinct(StringComparer.Ordinal);
        var subscriptions = topicNames.Select(topic =>
            SubscribeAsync(topic, stoppingToken).AsTask()
        );
        return Task.WhenAll(subscriptions);
    }

    /// <summary>
    /// Keeps this node subscribed to one topic until it stops: it opens the subscription, hands each notification to
    /// the handlers of the topic, and after a failure, including one that builds the topic's key, logs it and opens the
    /// subscription again after <see cref="RetryDelay"/>. The provider starts each new subscription with a resync.
    /// </summary>
    /// <param name="topic">The name of the topic to subscribe to.</param>
    /// <param name="stoppingToken">Signals that the host is stopping.</param>
    private async ValueTask SubscribeAsync(string topic, CancellationToken stoppingToken)
    {
        var topicHandlers = Handlers.Where(handler =>
            string.Equals(handler.Topic, topic, StringComparison.Ordinal)
        );
        IReadOnlyList<IChangeNotificationHandler> handlersOfTopic = [.. topicHandlers];

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var key = Topics.ForTopic(topic);
                var notifications = NotificationService.SubscribeAsync(
                    key,
                    options: null,
                    stoppingToken
                );
                await foreach (var notification in notifications.WithCancellation(stoppingToken))
                {
                    await DispatchAsync(topic, handlersOfTopic, notification, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                Logger.ChangeNotificationSubscriptionFailed(topic, exception);
            }

            try
            {
                await Task.Delay(RetryDelay, TimeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Hands one notification to each handler of its topic in turn: a resync goes to <see
    /// cref="IChangeNotificationHandler.HandleResyncAsync"/> and a message to <see
    /// cref="IChangeNotificationHandler.HandleAsync"/>. A handler that fails is logged and the next handler still runs;
    /// only a cancellation the host requested ends the dispatch.
    /// </summary>
    /// <param name="topic">The name of the topic the notification arrived on.</param>
    /// <param name="handlersOfTopic">The handlers registered for the topic.</param>
    /// <param name="notification">The notification to deliver.</param>
    /// <param name="cancellationToken">Signals that the host is stopping.</param>
    private async ValueTask DispatchAsync(
        string topic,
        IReadOnlyList<IChangeNotificationHandler> handlersOfTopic,
        Notification notification,
        CancellationToken cancellationToken
    )
    {
        var message = notification.IsResync
            ? null
            : SecureEncoding.UTF8.GetString(notification.Payload.Span);

        foreach (var handler in handlersOfTopic)
        {
            try
            {
                if (message is null)
                    await handler.HandleResyncAsync(cancellationToken);
                else
                    await handler.HandleAsync(message, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                Logger.ChangeNotificationHandlerFailed(topic, exception);
            }
        }
    }
}
