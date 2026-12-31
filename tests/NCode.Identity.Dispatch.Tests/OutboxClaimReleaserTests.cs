// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.Dispatch.Logging;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Dispatch.Outbox;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.Dispatch;

public class OutboxClaimReleaserTests : BaseTests
{
    private sealed class FakeCoordinator : IDispatchCoordinator
    {
        public List<string> Departed { get; } = [];
        public Exception? WatchFailure { get; set; }

        public ValueTask<string> GetClaimOwnerAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask PublishWakeAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<DispatchWake> WatchWakesAsync(
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public async IAsyncEnumerable<string> WatchDeparturesAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation]
                CancellationToken cancellationToken
        )
        {
            foreach (var owner in Departed)
            {
                await Task.Yield();
                yield return owner;
            }

            if (WatchFailure is not null)
            {
                throw WatchFailure;
            }
        }

        public ValueTask<IAsyncDisposable?> TryAcquirePermitAsync(
            DispatchPermitRequest request,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public ValueTask<bool> TryClaimPassAsync(
            string pass,
            TimeSpan interval,
            DateTimeOffset now,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();
    }

    public OutboxClaimReleaserTests()
    {
        MockFactory = CreateStrictMock<IStoreManagerFactory>();
        MockUnitOfWork = CreateStrictMock<IStoreManager>();
        MockStore = CreateStrictMock<IDispatchJobStore>();
    }

    private Mock<IStoreManagerFactory> MockFactory { get; }
    private Mock<IStoreManager> MockUnitOfWork { get; }
    private Mock<IDispatchJobStore> MockStore { get; }
    private FakeCoordinator Coordinator { get; } = new();
    private FakeTimeProvider Time { get; } = new();
    private FakeLogger<OutboxClaimReleaser> Logger { get; } = new();
    private DispatchDrainOptions Options { get; } = new() { Enabled = true };

    private OutboxClaimReleaser CreateReleaser() =>
        new(
            Coordinator,
            MockFactory.Object,
            Microsoft.Extensions.Options.Options.Create(Options),
            Time,
            Logger
        );

    private void SetupUnitsOfWork(int count)
    {
        MockFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockUnitOfWork.Object)
            .Verifiable(Times.Exactly(count));
        MockUnitOfWork
            .Setup(x => x.GetStore<IDispatchJobStore>())
            .Returns(MockStore.Object)
            .Verifiable(Times.Exactly(count));
        MockUnitOfWork
            .Setup(x => x.DisposeAsync())
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(count));
    }

    #region WatchAsync Tests

    [Fact]
    public async Task WatchAsync_WhenANodeDeparts_ReleasesItsClaims()
    {
        SetupUnitsOfWork(2);
        Coordinator.Departed.AddRange(["owner-a", "owner-b"]);
        MockStore
            .Setup(x => x.ReleaseOwnerAsync("owner-a", It.IsAny<CancellationToken>()))
            .ReturnsAsync(3)
            .Verifiable();
        MockStore
            .Setup(x => x.ReleaseOwnerAsync("owner-b", It.IsAny<CancellationToken>()))
            .ReturnsAsync(0)
            .Verifiable();
        var releaser = CreateReleaser();

        await releaser.WatchAsync(CancellationToken.None);

        var records = Logger.Collector.GetSnapshot();
        var released = Assert.Single(records, r => r.Id.Id == EventIds.OutboxClaimsReleased);
        Assert.Equal(LogLevel.Information, released.Level);
    }

    [Fact]
    public async Task WatchAsync_WhenTheReleaseFails_LogsItAndReleasesTheNextNodesClaims()
    {
        SetupUnitsOfWork(2);
        Coordinator.Departed.AddRange(["owner-a", "owner-b"]);
        MockStore
            .Setup(x => x.ReleaseOwnerAsync("owner-a", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database down"))
            .Verifiable();
        MockStore
            .Setup(x => x.ReleaseOwnerAsync("owner-b", It.IsAny<CancellationToken>()))
            .ReturnsAsync(1)
            .Verifiable();
        var releaser = CreateReleaser();

        await releaser.WatchAsync(CancellationToken.None);

        var records = Logger.Collector.GetSnapshot();
        Assert.Contains(records, r => r.Id.Id == EventIds.OutboxClaimsNotReleased);
        Assert.Contains(records, r => r.Id.Id == EventIds.OutboxClaimsReleased);
    }

    [Fact]
    public async Task WatchAsync_WhenTheWatchFails_LogsItAndReturns()
    {
        Coordinator.WatchFailure = new InvalidOperationException("provider down");
        var releaser = CreateReleaser();

        await releaser.WatchAsync(CancellationToken.None);

        var records = Logger.Collector.GetSnapshot();
        var failed = Assert.Single(records);
        Assert.Equal(EventIds.OutboxDepartureWatchFailed, failed.Id.Id);
    }

    #endregion

    #region ExecuteAsync Tests

    [Fact]
    public async Task ExecuteAsync_WhenNotEnabled_WatchesNothing()
    {
        Options.Enabled = false;
        using var releaser = CreateReleaser();

        await releaser.StartAsync(CancellationToken.None);
        await releaser.StopAsync(CancellationToken.None);

        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheWatchFails_OpensItAgainAfterThePollInterval()
    {
        Coordinator.WatchFailure = new InvalidOperationException("provider down");
        using var releaser = CreateReleaser();

        await releaser.StartAsync(CancellationToken.None);
        await WaitForFailuresAsync(1, CancellationToken.None);
        await WaitForFailuresAsync(2, CancellationToken.None);
        await releaser.StopAsync(CancellationToken.None);

        Assert.NotNull(releaser.ExecuteTask);
        Assert.True(releaser.ExecuteTask.IsCompletedSuccessfully);
    }

    private async ValueTask WaitForFailuresAsync(int count, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (
            Logger
                .Collector.GetSnapshot()
                .Count(r => r.Id.Id == EventIds.OutboxDepartureWatchFailed) < count
        )
        {
            // The delay that follows a failure may not be waiting yet, so time advances until it is.
            Time.Advance(Options.PollInterval);
            await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
        }
    }

    #endregion
}
