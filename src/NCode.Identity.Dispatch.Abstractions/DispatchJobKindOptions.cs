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
    /// Gets or sets the time one attempt of the kind's handlers may run before its token is cancelled, which fails the
    /// attempt. It must be greater than zero; the default is <see cref="DefaultTimeout"/>.
    /// </summary>
    public TimeSpan Timeout { get; set; } = DefaultTimeout;

    /// <summary>
    /// Gets or sets the most jobs of the kind that share one <see cref="ConcurrencyKey"/> and may run at once, or
    /// <c>0</c>, the default, for no bound. A value of <c>1</c> or more needs a <see cref="ConcurrencyKey"/>.
    /// </summary>
    public int MaxConcurrency { get; set; }

    /// <summary>
    /// Gets or sets the function that gives the concurrency key of a job of the kind, such as the origin of the
    /// endpoint it delivers to, or <see langword="null"/>, the default, when <see cref="MaxConcurrency"/> is <c>0</c>.
    /// </summary>
    public Func<IDispatchJob, string>? ConcurrencyKey { get; set; }
}
