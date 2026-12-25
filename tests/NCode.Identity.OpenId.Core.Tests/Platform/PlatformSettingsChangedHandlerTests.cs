// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Linq.Expressions;
using Microsoft.Extensions.Logging;
using Moq;
using NCode.Identity.OpenId.Coordination;
using NCode.Identity.OpenId.Platform;
using NCode.Identity.Persistence;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Platform;

public class PlatformSettingsChangedHandlerTests : BaseTests
{
    private const string PlatformId = OpenIdConstants.PlatformResourceId;

    private Mock<IMaterializedPlatformRegistry> MockRegistry { get; }
    private Mock<IChangeNotifier> MockChangeNotifier { get; }
    private Mock<TimeProvider> MockTimeProvider { get; }
    private PlatformSettingsChangedHandler Handler { get; }

    public PlatformSettingsChangedHandlerTests()
    {
        MockRegistry = CreateStrictMock<IMaterializedPlatformRegistry>();
        MockChangeNotifier = CreateStrictMock<IChangeNotifier>();
        MockTimeProvider = CreateStrictMock<TimeProvider>();
        MockTimeProvider
            .Setup(CreateTimerExpression)
            .Returns(
                (TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
                    TimeProvider.System.CreateTimer(callback, state, dueTime, period)
            )
            .Verifiable();
        Handler = new PlatformSettingsChangedHandler(
            MockRegistry.Object,
            MockChangeNotifier.Object,
            MockTimeProvider.Object,
            CreateLooseMock<ILogger<PlatformSettingsChangedHandler>>().Object
        );
    }

    private static Expression<Func<TimeProvider, ITimer>> CreateTimerExpression =>
        x =>
            x.CreateTimer(
                It.IsAny<TimerCallback>(),
                It.IsAny<object?>(),
                PostCommitWork.Timeout,
                Timeout.InfiniteTimeSpan
            );

    private static PlatformSettingsChangedCommand CreateCommand() => new(default, default);

    #region HandleAsync Tests

    [Fact]
    public async Task HandleAsync_RefreshesThePlatformSettingsAndAnnouncesTheChange()
    {
        using var cts = new CancellationTokenSource();
        var cancellationToken = cts.Token;
        var calls = new List<string>();
        MockRegistry
            .Setup(x => x.RefreshSettingsAsync(It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("refresh"))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockChangeNotifier
            .Setup(x =>
                x.PublishAsync(
                    PlatformSettingsChangeNotificationHandler.TopicName,
                    PlatformId,
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(() => calls.Add("announce"))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Handler.HandleAsync(CreateCommand(), cancellationToken);

        Assert.Equal(["refresh", "announce"], calls);
    }

    [Fact]
    public async Task HandleAsync_WhenTheRefreshFails_StillAnnouncesTheChange()
    {
        MockRegistry
            .Setup(x => x.RefreshSettingsAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The refresh failed."))
            .Verifiable();
        MockChangeNotifier
            .Setup(x =>
                x.PublishAsync(
                    PlatformSettingsChangeNotificationHandler.TopicName,
                    PlatformId,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Handler.HandleAsync(CreateCommand(), CancellationToken.None);
    }

    [Fact]
    public async Task HandleAsync_WhenTheAnnouncementFails_DoesNotThrow()
    {
        MockRegistry
            .Setup(x => x.RefreshSettingsAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var notificationFailure = new InvalidOperationException("The notification failed.");
        MockChangeNotifier
            .Setup(x =>
                x.PublishAsync(
                    PlatformSettingsChangeNotificationHandler.TopicName,
                    PlatformId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(notificationFailure)
            .Verifiable();

        await Handler.HandleAsync(CreateCommand(), CancellationToken.None);
    }

    [Fact]
    public async Task HandleAsync_WhenTheRefreshTimesOut_StillAnnouncesTheChange()
    {
        MockRegistry
            .Setup(x => x.RefreshSettingsAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("The refresh timed out."))
            .Verifiable();
        MockChangeNotifier
            .Setup(x =>
                x.PublishAsync(
                    PlatformSettingsChangeNotificationHandler.TopicName,
                    PlatformId,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Handler.HandleAsync(CreateCommand(), CancellationToken.None);
    }

    [Fact]
    public async Task HandleAsync_WhenTheAnnouncementTimesOut_DoesNotThrow()
    {
        MockRegistry
            .Setup(x => x.RefreshSettingsAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockChangeNotifier
            .Setup(x =>
                x.PublishAsync(
                    PlatformSettingsChangeNotificationHandler.TopicName,
                    PlatformId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new TaskCanceledException("The announcement timed out."))
            .Verifiable();

        await Handler.HandleAsync(CreateCommand(), CancellationToken.None);
    }

    [Fact]
    public async Task HandleAsync_WhenTheCallerCancels_StillRefreshesAndAnnounces()
    {
        var refreshToken = CancellationToken.None;
        var announcementToken = CancellationToken.None;
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        MockRegistry
            .Setup(x => x.RefreshSettingsAsync(It.IsAny<CancellationToken>()))
            .Callback((CancellationToken token) => refreshToken = token)
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockChangeNotifier
            .Setup(x =>
                x.PublishAsync(
                    PlatformSettingsChangeNotificationHandler.TopicName,
                    PlatformId,
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback((string _, string _, CancellationToken token) => announcementToken = token)
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Handler.HandleAsync(CreateCommand(), cancellation.Token);

        Assert.True(refreshToken.CanBeCanceled);
        Assert.False(refreshToken.IsCancellationRequested);
        Assert.True(announcementToken.CanBeCanceled);
        Assert.False(announcementToken.IsCancellationRequested);
    }

    [Fact]
    public async Task HandleAsync_BoundsTheRefreshAndTheAnnouncementByThePostCommitTimeout()
    {
        MockRegistry
            .Setup(x => x.RefreshSettingsAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockChangeNotifier
            .Setup(x =>
                x.PublishAsync(
                    PlatformSettingsChangeNotificationHandler.TopicName,
                    PlatformId,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Handler.HandleAsync(CreateCommand(), CancellationToken.None);

        MockTimeProvider.Verify(CreateTimerExpression, Times.Exactly(2));
    }

    #endregion
}
