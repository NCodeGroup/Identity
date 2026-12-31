// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Metrics;

namespace NCode.Identity.Dispatch.Outbox;

/// <summary>
/// Owns the instruments of the <see cref="DispatchMetrics.MeterName"/> meter, created once through the
/// <see cref="IMeterFactory"/> so each service provider has its own: the drainer counts each attempt through its
/// methods, and the backlog sampler reports the outbox's backlog, which the gauges read. Nothing touches the meter
/// directly.
/// </summary>
// See ADR-1558 and ADR-1197.
internal sealed class OutboxMetrics
{
    /// <summary>
    /// The name of the counter of the attempts to deliver a dispatch job, in `{attempt}`.
    /// </summary>
    internal const string AttemptsName = "ncode.identity.dispatch.job.attempts";

    /// <summary>
    /// The name of the gauge of the pending jobs, in `{job}`.
    /// </summary>
    internal const string PendingName = "ncode.identity.dispatch.jobs.pending";

    /// <summary>
    /// The name of the gauge of the seconds since the oldest pending job was created, in `s`.
    /// </summary>
    internal const string OldestPendingAgeName = "ncode.identity.dispatch.jobs.oldest_pending.age";

    /// <summary>
    /// The name of the gauge of the parked jobs, in `{job}`.
    /// </summary>
    internal const string ParkedName = "ncode.identity.dispatch.jobs.parked";

    /// <summary>
    /// The attribute that names the registered kind of an attempt's job, or <see cref="OtherKind"/>.
    /// </summary>
    internal const string KindAttribute = "ncode.identity.dispatch.kind";

    /// <summary>
    /// The attribute that names the result of an attempt: <see cref="DeliveredResult"/> or <see cref="FailedResult"/>.
    /// </summary>
    internal const string ResultAttribute = "ncode.identity.dispatch.result";

    /// <summary>
    /// The result of an attempt whose handlers delivered the job.
    /// </summary>
    internal const string DeliveredResult = "delivered";

    /// <summary>
    /// The result of an attempt that failed, whether the job is retried or parked.
    /// </summary>
    internal const string FailedResult = "failed";

    /// <summary>
    /// The value of the kind attribute for a job whose kind this node does not register, so a row never creates a
    /// series with a value it chose.
    /// </summary>
    internal const string OtherKind = "_OTHER";

    /// <summary>
    /// Gets the counter of the attempts to deliver a dispatch job.
    /// </summary>
    private Counter<long> Attempts { get; }

    /// <summary>
    /// Gets or sets the backlog the gauges report until the next one, or <see langword="null"/> before the first.
    /// </summary>
    private DispatchBacklog? Backlog { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxMetrics"/> class.
    /// </summary>
    /// <param name="meterFactory">The factory that creates the <see cref="DispatchMetrics.MeterName"/> meter.</param>
    public OutboxMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(DispatchMetrics.MeterName);
        Attempts = meter.CreateCounter<long>(
            AttemptsName,
            unit: "{attempt}",
            description: "The number of attempts to deliver a dispatch job, by the job's kind and result."
        );
        meter.CreateObservableGauge(
            PendingName,
            () => Observe(backlog => backlog.Pending),
            unit: "{job}",
            description: "The number of dispatch jobs that are pending, due or waiting out a back-off."
        );
        meter.CreateObservableGauge(
            OldestPendingAgeName,
            () => Observe(backlog => backlog.OldestPendingAge?.TotalSeconds ?? 0),
            unit: "s",
            description: "The seconds since the oldest pending dispatch job was created, 0 when none is pending."
        );
        meter.CreateObservableGauge(
            ParkedName,
            () => Observe(backlog => backlog.Parked),
            unit: "{job}",
            description: "The number of dispatch jobs that are parked and wait for a person."
        );
    }

    /// <summary>
    /// Counts an attempt whose handlers delivered the job.
    /// </summary>
    /// <param name="kind">The name of the job's kind, or <see langword="null"/> when this node registers none.</param>
    public void Delivered(string? kind) => Attempt(kind, DeliveredResult);

    /// <summary>
    /// Counts an attempt that failed, whether the job is retried or parked.
    /// </summary>
    /// <param name="kind">The name of the job's kind, or <see langword="null"/> when this node registers none.</param>
    public void Failed(string? kind) => Attempt(kind, FailedResult);

    /// <summary>
    /// Takes the outbox's backlog as the value the gauges report until the next one.
    /// </summary>
    /// <param name="backlog">The backlog the store read.</param>
    public void Report(DispatchBacklog backlog)
    {
        ArgumentNullException.ThrowIfNull(backlog);
        Backlog = backlog;
    }

    /// <summary>
    /// Counts one attempt under the job's kind and a result.
    /// </summary>
    private void Attempt(string? kind, string result)
    {
        var kindTag = new KeyValuePair<string, object?>(KindAttribute, kind ?? OtherKind);
        var resultTag = new KeyValuePair<string, object?>(ResultAttribute, result);
        Attempts.Add(1, kindTag, resultTag);
    }

    /// <summary>
    /// Reads one value of the last reported backlog for a gauge, or nothing before the first backlog.
    /// </summary>
    private IEnumerable<Measurement<T>> Observe<T>(Func<DispatchBacklog, T> select)
        where T : struct
    {
        var backlog = Backlog;
        if (backlog is not null)
        {
            var value = select(backlog);
            yield return new Measurement<T>(value);
        }
    }
}
