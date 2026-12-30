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

public class OutboxDeliveredPruneServiceTests : BaseTests
{
    private static DateTimeOffset Now { get; } = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

    private Mock<IStoreManagerFactory> MockFactory { get; }
    private Mock<IStoreManager> MockUnitOfWork { get; }
    private Mock<IDispatchJobStore> MockStore { get; }
    private Mock<IDispatchCoordinator> MockCoordinator { get; }
    private static TimeSpan WaitTimeout { get; } = TimeSpan.FromSeconds(10);

    private FakeTimeProvider Time { get; } = new(Now);
    private FakeLogger<OutboxDeliveredPruneService> Logger { get; } = new();

    private DispatchDrainOptions Options { get; } =
        new()
        {
            Enabled = true,
            DeliveredRetention = TimeSpan.FromDays(3),
            PruneInterval = TimeSpan.FromMinutes(30),
        };

    public OutboxDeliveredPruneServiceTests()
    {
        MockFactory = CreateStrictMock<IStoreManagerFactory>();
        MockUnitOfWork = CreateStrictMock<IStoreManager>();
        MockStore = CreateStrictMock<IDispatchJobStore>();
        MockCoordinator = CreateStrictMock<IDispatchCoordinator>();
    }

    private OutboxDeliveredPruneService CreateService() =>
        new(
            MockFactory.Object,
            MockCoordinator.Object,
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

    private void SetupClaim(bool claimed) =>
        MockCoordinator
            .Setup(x =>
                x.TryClaimPassAsync(
                    OutboxDeliveredPruneService.PassName,
                    Options.PruneInterval,
                    Now,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(claimed)
            .Verifiable(Times.Once);

    #region RunAsync Tests

    [Fact]
    public async Task RunAsync_WhenAnotherReplicaClaimedTheWindow_PrunesNothing()
    {
        SetupClaim(claimed: false);
        var service = CreateService();

        await service.RunAsync(CancellationToken.None);

        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    [Fact]
    public async Task RunAsync_WhenThisReplicaClaimedTheWindow_PrunesBatchesUntilOneIsNotFull()
    {
        SetupClaim(claimed: true);
        SetupUnitsOfWork(2);
        var batches = new Queue<int>([OutboxDeliveredPruneService.BatchSize, 7]);
        MockStore
            .Setup(x =>
                x.PruneDeliveredAsync(
                    Options.DeliveredRetention,
                    OutboxDeliveredPruneService.BatchSize,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() => batches.Dequeue())
            .Verifiable(Times.Exactly(2));
        var service = CreateService();

        await service.RunAsync(CancellationToken.None);

        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(EventIds.OutboxDeliveredPruned, record.Id.Id);
        Assert.Equal(LogLevel.Information, record.Level);
    }

    [Fact]
    public async Task RunAsync_WhenTheClaimCannotBeDecided_LogsItAndPrunesNothing()
    {
        MockCoordinator
            .Setup(x =>
                x.TryClaimPassAsync(
                    OutboxDeliveredPruneService.PassName,
                    Options.PruneInterval,
                    Now,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new InvalidOperationException("down"))
            .Verifiable(Times.Once);
        var service = CreateService();

        await service.RunAsync(CancellationToken.None);

        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(EventIds.OutboxPruneFailed, record.Id.Id);
        Assert.Equal(LogLevel.Warning, record.Level);
    }

    [Fact]
    public async Task RunAsync_WhenAPruneFails_LogsItAndEndsThePass()
    {
        SetupClaim(claimed: true);
        SetupUnitsOfWork(1);
        MockStore
            .Setup(x =>
                x.PruneDeliveredAsync(
                    Options.DeliveredRetention,
                    OutboxDeliveredPruneService.BatchSize,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new InvalidOperationException("down"))
            .Verifiable(Times.Once);
        var service = CreateService();

        await service.RunAsync(CancellationToken.None);

        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(EventIds.OutboxPruneFailed, record.Id.Id);
    }

    #endregion

    #region ExecuteAsync Tests

    [Fact]
    public async Task StartAsync_WhenTheReplicaDrains_RunsAPassOnEachInterval()
    {
        var pass = new TaskCompletionSource<DateTimeOffset>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        MockCoordinator
            .Setup(x =>
                x.TryClaimPassAsync(
                    OutboxDeliveredPruneService.PassName,
                    Options.PruneInterval,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<string, TimeSpan, DateTimeOffset, CancellationToken>(
                (_, _, now, _) => pass.TrySetResult(now)
            )
            .ReturnsAsync(false)
            .Verifiable(Times.AtLeastOnce);
        var service = CreateService();

        await service.StartAsync(CancellationToken.None);
        Assert.False(pass.Task.IsCompleted);
        // The hosted service creates its timer on its own thread, so the clock advances until a tick arrives.
        using var limit = new CancellationTokenSource(WaitTimeout);
        while (!pass.Task.IsCompleted)
        {
            Time.Advance(Options.PruneInterval);
            await Task.Delay(10, limit.Token);
        }

        var claimedAt = await pass.Task;
        await service.StopAsync(CancellationToken.None);

        Assert.True(claimedAt >= Now + Options.PruneInterval);
    }

    [Fact]
    public async Task StartAsync_WhenTheReplicaDoesNotDrain_ClaimsAndPrunesNothingEvenAfterAnInterval()
    {
        Options.Enabled = false;
        var service = CreateService();

        await service.StartAsync(CancellationToken.None);
        Time.Advance(Options.PruneInterval);
        await service.StopAsync(CancellationToken.None);

        Assert.Empty(MockCoordinator.Invocations);
        Assert.Empty(MockFactory.Invocations);
        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    #endregion
}
