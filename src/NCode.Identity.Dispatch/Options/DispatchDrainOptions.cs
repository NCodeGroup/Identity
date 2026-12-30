// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch.Options;

/// <summary>
/// Configures how each replica drains the durable outbox of dispatched jobs: whether it drains at all, how long a claim
/// on a job lasts, how often it polls for due jobs, how many claimed jobs it runs at once, how many jobs of one tenant
/// run at once across the cell, how often it reports the backlog and how long delivered jobs are kept. A replica that
/// does not drain neither reports the backlog nor prunes.
/// </summary>
// See ADR-1558.
[PublicAPI]
public sealed class DispatchDrainOptions
{
    /// <summary>
    /// Gets the name of the configuration section that binds these options.
    /// </summary>
    public const string SectionName = "Dispatch:Drain";

    /// <summary>
    /// Gets the longest <see cref="DeliveredRetention"/> a host accepts, 100 years of 365 days, which any store's clock
    /// can subtract from the present.
    /// </summary>
    public static TimeSpan MaxDeliveredRetention { get; } = TimeSpan.FromDays(36500);

    /// <summary>
    /// Gets or sets a value that indicates whether this replica drains the outbox. A replica that only produces jobs
    /// sets it to <c>false</c>. The default is <c>true</c>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets how long a claim on a job lasts before another replica can claim the job again. It must be greater
    /// than zero and greater than the longest timeout of a registered job kind. The default is 10 minutes.
    /// </summary>
    public TimeSpan ClaimDuration { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Gets or sets how long the drainer waits before it looks for due jobs again when a pass claimed fewer jobs than
    /// it may run at once. It must be between 1 millisecond and 4,294,967,294 milliseconds, about 49.7 days, the
    /// periods a timer accepts. The default is 5 seconds.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets the most jobs one pass claims and runs at once. It must be at least <c>1</c>. The default is
    /// <c>16</c>.
    /// </summary>
    public int MaxConcurrentJobs { get; set; } = 16;

    /// <summary>
    /// Gets or sets the most jobs of one tenant that run at once across every replica of the cell, so one tenant's
    /// burst leaves room for the others. <c>0</c> sets no bound. It must not be negative. The default is <c>8</c>.
    /// </summary>
    public int MaxInFlightPerTenant { get; set; } = 8;

    /// <summary>
    /// Gets or sets how long a job that found no permit waits before it is due again, which a drainer randomizes
    /// between half of it and all of it. It must be between 1 millisecond and 4,294,967,294 milliseconds, the periods a
    /// timer accepts. The default is 2 seconds.
    /// </summary>
    public TimeSpan PermitDeferral { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Gets or sets how often the replica reads the outbox's backlog to report it as metrics. It must be between 1
    /// millisecond and 4,294,967,294 milliseconds, the periods a timer accepts. The default is 15 seconds.
    /// </summary>
    public TimeSpan MetricsInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Gets or sets how long a delivered job is kept before the prune pass deletes it. It must be greater than zero and
    /// at most <see cref="MaxDeliveredRetention"/>, so the store can subtract it from its clock. The default is 7 days.
    /// </summary>
    public TimeSpan DeliveredRetention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Gets or sets how often the prune pass deletes the delivered jobs older than <see cref="DeliveredRetention"/>,
    /// which one replica of the cell runs in each interval. It must be between 1 millisecond and 4,294,967,294
    /// milliseconds, the periods a timer accepts. The default is 1 hour.
    /// </summary>
    public TimeSpan PruneInterval { get; set; } = TimeSpan.FromHours(1);
}
