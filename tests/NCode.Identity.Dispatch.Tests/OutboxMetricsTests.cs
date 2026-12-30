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
    // The names, units and attributes are the metrics reference's contract, so the tests spell them out.
    private const string MeterName = "NCode.Identity.Dispatch";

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
        where T : struct => new(MeterFactory, MeterName, name);

    private static DispatchBacklog CreateBacklog(
        long pending,
        TimeSpan? oldestPendingAge,
        long parked
    ) =>
        new()
        {
            Pending = pending,
            OldestPendingAge = oldestPendingAge,
            Parked = parked,
        };

    #region Report Tests

    [Fact]
    public void Report_WhenABacklogIsReported_GaugesThePendingCount()
    {
        var pending = Collect<long>("ncode.identity.dispatch.jobs.pending");
        var backlog = CreateBacklog(7, TimeSpan.FromSeconds(90), 2);

        Metrics.Report(backlog);
        pending.RecordObservableInstruments();

        var measurements = pending.GetMeasurementSnapshot();
        var measurement = Assert.Single(measurements);
        Assert.Equal(7, measurement.Value);
        Assert.Equal("{job}", pending.Instrument?.Unit);
    }

    [Fact]
    public void Report_WhenABacklogIsReported_GaugesTheOldestPendingAgeInSeconds()
    {
        var age = Collect<double>("ncode.identity.dispatch.jobs.oldest_pending.age");
        var backlog = CreateBacklog(7, TimeSpan.FromSeconds(90), 2);

        Metrics.Report(backlog);
        age.RecordObservableInstruments();

        var measurements = age.GetMeasurementSnapshot();
        var measurement = Assert.Single(measurements);
        Assert.Equal(90, measurement.Value);
        Assert.Equal("s", age.Instrument?.Unit);
    }

    [Fact]
    public void Report_WhenABacklogIsReported_GaugesTheParkedCount()
    {
        var parked = Collect<long>("ncode.identity.dispatch.jobs.parked");
        var backlog = CreateBacklog(7, TimeSpan.FromSeconds(90), 2);

        Metrics.Report(backlog);
        parked.RecordObservableInstruments();

        var measurements = parked.GetMeasurementSnapshot();
        var measurement = Assert.Single(measurements);
        Assert.Equal(2, measurement.Value);
        Assert.Equal("{job}", parked.Instrument?.Unit);
    }

    [Fact]
    public void Report_WhenNothingIsPending_GaugesAZeroAge()
    {
        var age = Collect<double>("ncode.identity.dispatch.jobs.oldest_pending.age");
        var backlog = CreateBacklog(0, null, 0);

        Metrics.Report(backlog);
        age.RecordObservableInstruments();

        var measurements = age.GetMeasurementSnapshot();
        var measurement = Assert.Single(measurements);
        Assert.Equal(0, measurement.Value);
    }

    [Fact]
    public void Report_WhenNoBacklogWasReported_GaugesNothing()
    {
        var pending = Collect<long>("ncode.identity.dispatch.jobs.pending");

        pending.RecordObservableInstruments();

        var measurements = pending.GetMeasurementSnapshot();
        Assert.Empty(measurements);
    }

    #endregion

    #region Delivered Tests

    [Fact]
    public void Delivered_WhenAKindIsGiven_CountsADeliveredAttemptOfThatKind()
    {
        var attempts = Collect<long>("ncode.identity.dispatch.job.attempts");

        Metrics.Delivered("mail-delivery");

        var measurements = attempts.GetMeasurementSnapshot();
        var measurement = Assert.Single(measurements);
        Assert.Equal(1, measurement.Value);
        Assert.Equal("mail-delivery", measurement.Tags["ncode.identity.dispatch.kind"]);
        Assert.Equal("delivered", measurement.Tags["ncode.identity.dispatch.result"]);
        Assert.Equal("{attempt}", attempts.Instrument?.Unit);
    }

    #endregion

    #region Failed Tests

    [Fact]
    public void Failed_WhenAKindIsGiven_CountsAFailedAttemptOfThatKind()
    {
        var attempts = Collect<long>("ncode.identity.dispatch.job.attempts");

        Metrics.Failed("mail-delivery");

        var measurements = attempts.GetMeasurementSnapshot();
        var measurement = Assert.Single(measurements);
        Assert.Equal("mail-delivery", measurement.Tags["ncode.identity.dispatch.kind"]);
        Assert.Equal("failed", measurement.Tags["ncode.identity.dispatch.result"]);
    }

    [Fact]
    public void Failed_WhenTheKindIsNotRegistered_CountsItUnderOther()
    {
        var attempts = Collect<long>("ncode.identity.dispatch.job.attempts");

        Metrics.Failed(null);

        var measurements = attempts.GetMeasurementSnapshot();
        var measurement = Assert.Single(measurements);
        Assert.Equal("_OTHER", measurement.Tags["ncode.identity.dispatch.kind"]);
    }

    #endregion
}
