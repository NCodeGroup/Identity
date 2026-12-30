// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NCode.Identity.Dispatch.Outbox;
using Xunit;

namespace NCode.Identity.Dispatch;

public class OutboxMetricsTests : IAsyncLifetime
{
    private ServiceProvider Provider { get; }
    private IMeterFactory MeterFactory { get; }
    private OutboxMetrics Metrics { get; }

    public OutboxMetricsTests()
    {
        Provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        MeterFactory = Provider.GetRequiredService<IMeterFactory>();
        Metrics = new OutboxMetrics(MeterFactory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await Provider.DisposeAsync();

    private MetricCollector<T> Collect<T>(string name)
        where T : struct => new(MeterFactory, DispatchMetrics.MeterName, name);

    #region Report Tests

    [Fact]
    public void Report_WhenABacklogIsReported_GaugesTheCountsAndTheOldestAge()
    {
        var pending = Collect<long>(OutboxMetrics.PendingName);
        var age = Collect<double>(OutboxMetrics.OldestPendingAgeName);
        var parked = Collect<long>(OutboxMetrics.ParkedName);
        var backlog = new DispatchBacklog
        {
            Pending = 7,
            OldestPendingAge = TimeSpan.FromSeconds(90),
            Parked = 2,
        };

        Metrics.Report(backlog);
        pending.RecordObservableInstruments();
        age.RecordObservableInstruments();
        parked.RecordObservableInstruments();

        Assert.Equal(7, Assert.Single(pending.GetMeasurementSnapshot()).Value);
        Assert.Equal(90, Assert.Single(age.GetMeasurementSnapshot()).Value);
        Assert.Equal(2, Assert.Single(parked.GetMeasurementSnapshot()).Value);
    }

    [Fact]
    public void Report_WhenNothingIsPending_GaugesAZeroAge()
    {
        var age = Collect<double>(OutboxMetrics.OldestPendingAgeName);
        var backlog = new DispatchBacklog
        {
            Pending = 0,
            OldestPendingAge = null,
            Parked = 0,
        };

        Metrics.Report(backlog);
        age.RecordObservableInstruments();

        Assert.Equal(0, Assert.Single(age.GetMeasurementSnapshot()).Value);
    }

    [Fact]
    public void Report_WhenNoBacklogWasReported_GaugesNothing()
    {
        var pending = Collect<long>(OutboxMetrics.PendingName);

        pending.RecordObservableInstruments();

        Assert.Empty(pending.GetMeasurementSnapshot());
    }

    #endregion

    #region Attempt Tests

    [Fact]
    public void Delivered_WhenAKindIsGiven_CountsAnAttemptByKindAndResult()
    {
        var attempts = Collect<long>(OutboxMetrics.AttemptsName);

        Metrics.Delivered("mail");
        Metrics.Failed("mail");
        Metrics.Failed(null);

        var snapshot = attempts.GetMeasurementSnapshot();
        Assert.Equal(3, snapshot.Count);
        Assert.Equal("mail", snapshot[0].Tags[OutboxMetrics.KindAttribute]);
        Assert.Equal(
            OutboxMetrics.DeliveredResult,
            snapshot[0].Tags[OutboxMetrics.ResultAttribute]
        );
        Assert.Equal(OutboxMetrics.FailedResult, snapshot[1].Tags[OutboxMetrics.ResultAttribute]);
        Assert.Equal(OutboxMetrics.OtherKind, snapshot[2].Tags[OutboxMetrics.KindAttribute]);
    }

    #endregion
}
