// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Configures a registered <see cref="DispatchJobKind"/>: how long one attempt of its handlers may run, and how many of
/// its jobs that share a concurrency key may run at once.
/// </summary>
// See ADR-1558.
[PublicAPI]
public sealed class DispatchJobKindOptions
{
    /// <summary>
    /// Gets the time one attempt of a kind's handlers may run unless its registration sets another: five minutes.
    /// </summary>
    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets the longest time one attempt of a kind's handlers may run: <c>4294967294</c> milliseconds, about 49.7 days,
    /// the longest delay after which a <see cref="CancellationTokenSource"/> cancels its token.
    /// </summary>
    public static TimeSpan MaxTimeout { get; } = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    /// <summary>
    /// Gets or sets the time one attempt of the kind's handlers may run before its token is cancelled, which fails the
    /// attempt. It must be greater than zero and at most <see cref="MaxTimeout"/>; the default is
    /// <see cref="DefaultTimeout"/>.
    /// </summary>
    public TimeSpan Timeout { get; set; } = DefaultTimeout;

    /// <summary>
    /// Gets or sets the most jobs of the kind that share one <see cref="ConcurrencyKey"/> and may run at once, or
    /// <c>0</c>, the default, for no bound. A value of <c>1</c> or more needs a <see cref="ConcurrencyKey"/>. A
    /// dispatcher that drains a shared store of jobs bounds the kind's deliveries by it; the in-process dispatcher does
    /// not read it, and its consumer limit bounds every kind's jobs together.
    /// </summary>
    public int MaxConcurrency { get; set; }

    /// <summary>
    /// Gets or sets the function that gives the concurrency key of a job of the kind, such as the origin of the
    /// endpoint it delivers to, or <see langword="null"/>, the default, when <see cref="MaxConcurrency"/> is <c>0</c>.
    /// As <see cref="MaxConcurrency"/>, it is read by a dispatcher that drains a shared store of jobs, never by the
    /// in-process dispatcher.
    /// </summary>
    public Func<IDispatchJob, string>? ConcurrencyKey { get; set; }
}
