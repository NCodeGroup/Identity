// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch.Options;

/// <summary>
/// Configures how each replica drains the durable outbox of dispatched jobs: whether it drains at all, how long a claim
/// on a job lasts, how often it polls for due jobs and how many claimed jobs it runs at once.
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
}
