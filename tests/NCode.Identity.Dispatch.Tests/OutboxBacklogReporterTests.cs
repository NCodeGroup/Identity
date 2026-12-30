// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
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

public class OutboxBacklogReporterTests : BaseTests, IAsyncLifetime
{
    private ServiceProvider Provider { get; }
    private Mock<IStoreManagerFactory> MockFactory { get; }
    private Mock<IStoreManager> MockUnitOfWork { get; }
    private Mock<IDispatchJobStore> MockStore { get; }
    private OutboxMetrics Metrics { get; }
    private MetricCollector<long> PendingCollector { get; }
    private FakeTimeProvider Time { get; } = new();
    private FakeLogger<OutboxBacklogReporter> Logger { get; } = new();
    private DispatchDrainOptions Options { get; } = new() { Enabled = true };

    private static TimeSpan WaitTimeout { get; } = TimeSpan.FromSeconds(10);

    public OutboxBacklogReporterTests()
    {
        Provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var meterFactory = Provider.GetRequiredService<IMeterFactory>();
        Metrics = new OutboxMetrics(meterFactory);
        PendingCollector = new MetricCollector<long>(
            meterFactory,
            DispatchMetrics.MeterName,
            OutboxMetrics.PendingName
        );

        MockFactory = CreateStrictMock<IStoreManagerFactory>();
        MockUnitOfWork = CreateStrictMock<IStoreManager>();
        MockStore = CreateStrictMock<IDispatchJobStore>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await Provider.DisposeAsync();

    private OutboxBacklogReporter CreateReporter() =>
        new(
            MockFactory.Object,
            Metrics,
            Microsoft.Extensions.Options.Options.Create(Options),
            Time,
            Logger
        );

    private void SetupUnitOfWork() => SetupUnitsOfWork(1);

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

    #region SampleAsync Tests

    [Fact]
    public async Task SampleAsync_WhenTheStoreReadsTheBacklog_ReportsItToTheGauges()
    {
        SetupUnitOfWork();
        var backlog = new DispatchBacklog
        {
            Pending = 4,
            OldestPendingAge = TimeSpan.FromMinutes(1),
            Parked = 1,
        };
        MockStore
            .Setup(x => x.GetBacklogAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(backlog)
            .Verifiable(Times.Once);
        var reporter = CreateReporter();

        await reporter.SampleAsync(CancellationToken.None);

        PendingCollector.RecordObservableInstruments();
        var measurements = PendingCollector.GetMeasurementSnapshot();
        var measurement = Assert.Single(measurements);
        Assert.Equal(4, measurement.Value);
    }

    [Fact]
    public async Task SampleAsync_WhenTheStoreFails_LogsItAndKeepsTheLastBacklog()
    {
        SetupUnitOfWork();
        MockStore
            .Setup(x => x.GetBacklogAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("down"))
            .Verifiable(Times.Once);
        var reporter = CreateReporter();

        await reporter.SampleAsync(CancellationToken.None);

        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(EventIds.OutboxBacklogSampleFailed, record.Id.Id);
        Assert.Equal(LogLevel.Warning, record.Level);
        PendingCollector.RecordObservableInstruments();
        Assert.Empty(PendingCollector.GetMeasurementSnapshot());
    }

    #endregion

    #region ExecuteAsync Tests

    [Fact]
    public async Task StartAsync_WhenTheReplicaDrains_SamplesAtTheStartAndOnEachInterval()
    {
        var samples = new List<TaskCompletionSource>
        {
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var count = 0;
        SetupUnitsOfWork(2);
        MockStore
            .Setup(x => x.GetBacklogAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                var index = Interlocked.Increment(ref count) - 1;
                samples[index].TrySetResult();
                var backlog = new DispatchBacklog
                {
                    Pending = index,
                    OldestPendingAge = null,
                    Parked = 0,
                };
                return ValueTask.FromResult(backlog);
            })
            .Verifiable(Times.Exactly(2));
        var reporter = CreateReporter();

        await reporter.StartAsync(CancellationToken.None);
        await samples[0].Task.WaitAsync(WaitTimeout);
        // The first sample is taken before the timer's first wait, so a tick is pending once the clock advances.
        Time.Advance(Options.MetricsInterval);
        await samples[1].Task.WaitAsync(WaitTimeout);
        await reporter.StopAsync(CancellationToken.None);

        PendingCollector.RecordObservableInstruments();
        var measurements = PendingCollector.GetMeasurementSnapshot();
        var measurement = Assert.Single(measurements);
        Assert.Equal(1, measurement.Value);
    }

    [Fact]
    public async Task StartAsync_WhenTheReplicaDoesNotDrain_ReadsNothingEvenAfterAnInterval()
    {
        Options.Enabled = false;
        var reporter = CreateReporter();

        await reporter.StartAsync(CancellationToken.None);
        Time.Advance(Options.MetricsInterval);
        await reporter.StopAsync(CancellationToken.None);

        Assert.Empty(MockFactory.Invocations);
        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    #endregion
}
