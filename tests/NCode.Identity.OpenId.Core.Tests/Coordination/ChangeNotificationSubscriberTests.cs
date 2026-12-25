// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.OpenId.Coordination;
using NCode.Identity.OpenId.Logging;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

public sealed class ChangeNotificationSubscriberTests : BaseTests, IAsyncLifetime
{
    private const string Topic = "tenant-changed";

    private static TimeSpan WaitTimeout { get; } = TimeSpan.FromSeconds(10);

    private FakeTimeProvider TimeProvider { get; } = new();

    private ServiceProvider ServiceProvider { get; }

    private ChangeNotificationTopics Topics { get; }

    public ChangeNotificationSubscriberTests()
    {
        ServiceProvider = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
        var hostOptions = new CoordinationHostOptions { Cluster = SingleNodeCoordination.Cluster };
        var options = Options.Create(hostOptions);
        Topics = new ChangeNotificationTopics(options);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ServiceProvider.DisposeAsync();

    private INotificationService SharedNotifications =>
        ServiceProvider.GetRequiredService<INotificationService>();

    private ChangeNotificationSubscriber CreateSubscriber(
        INotificationService notificationService,
        params IChangeNotificationHandler[] handlers
    ) =>
        CreateSubscriber(
            notificationService,
            new FakeLogger<ChangeNotificationSubscriber>(),
            TimeSpan.Zero,
            handlers
        );

    private ChangeNotificationSubscriber CreateSubscriber(
        INotificationService notificationService,
        FakeLogger<ChangeNotificationSubscriber> logger,
        TimeSpan retryDelay,
        params IChangeNotificationHandler[] handlers
    ) =>
        new(notificationService, Topics, handlers, TimeProvider, logger)
        {
            RetryDelay = retryDelay,
        };

    private static async IAsyncEnumerable<Notification> StreamAsync(
        IEnumerable<Notification> notifications,
        bool fail,
        [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken = default
    )
    {
        foreach (var notification in notifications)
        {
            yield return notification;
        }

        if (fail)
            throw new InvalidOperationException("The provider lost the subscription.");

        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }

    #region ExecuteAsync Tests

    [Fact]
    public async Task ExecuteAsync_DeliversAChangeOnOneNodeToAnotherNode()
    {
        var handlerA = new RecordingHandler(Topic);
        var handlerB = new RecordingHandler(Topic);
        using var nodeA = CreateSubscriber(SharedNotifications, handlerA);
        using var nodeB = CreateSubscriber(SharedNotifications, handlerB);
        var notifier = new ChangeNotifier(SharedNotifications, Topics);
        await nodeA.StartAsync(CancellationToken.None);
        await nodeB.StartAsync(CancellationToken.None);
        var startedA = await handlerA.TakeAsync(1);
        var startedB = await handlerB.TakeAsync(1);

        await notifier.PublishAsync(Topic, "tenant-1", CancellationToken.None);

        var receivedA = await handlerA.TakeAsync(1);
        var receivedB = await handlerB.TakeAsync(1);
        Assert.Equal(["resync"], startedA);
        Assert.Equal(["resync"], startedB);
        Assert.Equal(["message:tenant-1"], receivedA);
        Assert.Equal(["message:tenant-1"], receivedB);
        await nodeA.StopAsync(CancellationToken.None);
        await nodeB.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheProviderSignalsAGap_TellsTheHandlersToResync()
    {
        var key = Topics.ForTopic(Topic);
        var payload = "tenant-1"u8.ToArray();
        var started = Notification.Resync(key, 0);
        var before = Notification.Message(key, 1, payload);
        var gap = Notification.Resync(key, 5);
        var after = Notification.Message(key, 6, payload);
        Notification[] notifications = [started, before, gap, after];
        var mockNotifications = CreateStrictMock<INotificationService>();
        mockNotifications
            .Setup(x => x.SubscribeAsync(key, null, It.IsAny<CancellationToken>()))
            .Returns(
                (CoordinationKey _, OperationOptions? _, CancellationToken token) =>
                    StreamAsync(notifications, fail: false, token)
            )
            .Verifiable();
        var handler = new RecordingHandler(Topic);
        using var subscriber = CreateSubscriber(mockNotifications.Object, handler);

        await subscriber.StartAsync(CancellationToken.None);

        var received = await handler.TakeAsync(4);
        Assert.Equal(["resync", "message:tenant-1", "resync", "message:tenant-1"], received);
        await subscriber.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheSubscriptionFails_SubscribesAgainAndResyncs()
    {
        var key = Topics.ForTopic(Topic);
        var started = Notification.Resync(key, 0);
        Notification[] notifications = [started];
        var attempts = 0;
        var mockNotifications = CreateStrictMock<INotificationService>();
        mockNotifications
            .Setup(x => x.SubscribeAsync(key, null, It.IsAny<CancellationToken>()))
            .Returns(
                (CoordinationKey _, OperationOptions? _, CancellationToken token) =>
                    StreamAsync(notifications, fail: ++attempts == 1, token)
            )
            .Verifiable();
        var handler = new RecordingHandler(Topic);
        var logger = new FakeLogger<ChangeNotificationSubscriber>();
        using var subscriber = CreateSubscriber(
            mockNotifications.Object,
            logger,
            TimeSpan.Zero,
            handler
        );

        await subscriber.StartAsync(CancellationToken.None);

        var received = await handler.TakeAsync(2);
        Assert.Equal(["resync", "resync"], received);
        await subscriber.StopAsync(CancellationToken.None);
        Assert.Equal(2, attempts);
        AssertSingleWarning(logger, EventIds.ChangeNotificationSubscriptionFailed);
    }

    [Fact]
    public async Task ExecuteAsync_WhenAHandlerFails_KeepsDelivering()
    {
        var failingHandler = new RecordingHandler(Topic) { FailMessages = true };
        var handler = new RecordingHandler(Topic);
        var logger = new FakeLogger<ChangeNotificationSubscriber>();
        using var subscriber = CreateSubscriber(
            SharedNotifications,
            logger,
            TimeSpan.Zero,
            failingHandler,
            handler
        );
        var notifier = new ChangeNotifier(SharedNotifications, Topics);
        await subscriber.StartAsync(CancellationToken.None);
        await handler.TakeAsync(1);

        await notifier.PublishAsync(Topic, "tenant-1", CancellationToken.None);
        await notifier.PublishAsync(Topic, "tenant-2", CancellationToken.None);

        var received = await handler.TakeAsync(2);
        Assert.Equal(["message:tenant-1", "message:tenant-2"], received);
        await subscriber.StopAsync(CancellationToken.None);
        var failures = logger
            .Collector.GetSnapshot()
            .Where(x => x.Id.Id == EventIds.ChangeNotificationHandlerFailed)
            .ToList();
        Assert.Equal(2, failures.Count);
        Assert.All(failures, x => Assert.Equal(LogLevel.Warning, x.Level));
    }

    [Fact]
    public async Task ExecuteAsync_WhenAHandlerFailsOnAResync_StillResyncsTheOtherHandlers()
    {
        var failingHandler = new RecordingHandler(Topic) { FailResyncs = true };
        var handler = new RecordingHandler(Topic);
        var logger = new FakeLogger<ChangeNotificationSubscriber>();
        using var subscriber = CreateSubscriber(
            SharedNotifications,
            logger,
            TimeSpan.Zero,
            failingHandler,
            handler
        );

        await subscriber.StartAsync(CancellationToken.None);

        var received = await handler.TakeAsync(1);
        Assert.Equal(["resync"], received);
        await subscriber.StopAsync(CancellationToken.None);
        AssertSingleWarning(logger, EventIds.ChangeNotificationHandlerFailed);
    }

    [Fact]
    public async Task ExecuteAsync_WhenStoppedDuringTheRetryBackOff_StopsCleanly()
    {
        var key = Topics.ForTopic(Topic);
        var attempted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var mockNotifications = CreateStrictMock<INotificationService>();
        mockNotifications
            .Setup(x => x.SubscribeAsync(key, null, It.IsAny<CancellationToken>()))
            .Returns(
                (CoordinationKey _, OperationOptions? _, CancellationToken token) =>
                {
                    attempted.TrySetResult();
                    return StreamAsync([], fail: true, token);
                }
            )
            .Verifiable();
        using var subscriber = CreateSubscriber(
            mockNotifications.Object,
            new FakeLogger<ChangeNotificationSubscriber>(),
            TimeSpan.FromHours(1),
            new RecordingHandler(Topic)
        );
        await subscriber.StartAsync(CancellationToken.None);
        await attempted.Task.WaitAsync(WaitTimeout);

        await subscriber.StopAsync(CancellationToken.None).WaitAsync(WaitTimeout);

        mockNotifications.Verify(
            x => x.SubscribeAsync(key, null, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task ExecuteAsync_WhenStoppedWhileAHandlerRuns_LogsNoFailure()
    {
        var blockingHandler = new RecordingHandler(Topic) { BlockMessages = true };
        var logger = new FakeLogger<ChangeNotificationSubscriber>();
        using var subscriber = CreateSubscriber(
            SharedNotifications,
            logger,
            TimeSpan.Zero,
            blockingHandler
        );
        var notifier = new ChangeNotifier(SharedNotifications, Topics);
        await subscriber.StartAsync(CancellationToken.None);
        await blockingHandler.TakeAsync(1);
        await notifier.PublishAsync(Topic, "tenant-1", CancellationToken.None);
        await blockingHandler.Entered.Task.WaitAsync(WaitTimeout);

        await subscriber.StopAsync(CancellationToken.None).WaitAsync(WaitTimeout);

        Assert.DoesNotContain(
            logger.Collector.GetSnapshot(),
            x =>
                x.Id.Id == EventIds.ChangeNotificationHandlerFailed
                || x.Id.Id == EventIds.ChangeNotificationSubscriptionFailed
        );
    }

    #endregion

    private static void AssertSingleWarning(
        FakeLogger<ChangeNotificationSubscriber> logger,
        int eventId
    )
    {
        var entry = Assert.Single(logger.Collector.GetSnapshot(), x => x.Id.Id == eventId);
        Assert.Equal(LogLevel.Warning, entry.Level);
    }

    /// <summary>
    /// Records what reaches a handler, in order, so a test can wait for each delivery.
    /// </summary>
    private sealed class RecordingHandler(string topic) : IChangeNotificationHandler
    {
        private Channel<string> Received { get; } = Channel.CreateUnbounded<string>();

        public string Topic { get; } = topic;

        public bool FailMessages { get; init; }

        public bool FailResyncs { get; init; }

        public bool BlockMessages { get; init; }

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<IReadOnlyList<string>> TakeAsync(
            int count,
            CancellationToken cancellationToken = default
        )
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(WaitTimeout);
            var received = new List<string>(count);
            while (received.Count < count)
            {
                var next = await Received.Reader.ReadAsync(timeout.Token);
                received.Add(next);
            }

            return received;
        }

        public async ValueTask HandleAsync(string message, CancellationToken cancellationToken)
        {
            if (FailMessages)
                throw new InvalidOperationException("The handler failed.");

            if (BlockMessages)
            {
                Entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            Received.Writer.TryWrite("message:" + message);
        }

        public ValueTask HandleResyncAsync(CancellationToken cancellationToken)
        {
            if (FailResyncs)
                throw new InvalidOperationException("The handler failed.");

            Received.Writer.TryWrite("resync");
            return ValueTask.CompletedTask;
        }
    }
}
