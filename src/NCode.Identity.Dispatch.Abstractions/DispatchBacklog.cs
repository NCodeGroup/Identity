// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Represents the backlog of the dispatch outbox as an <see cref="IDispatchJobStore"/> reads it: the jobs that wait to
/// be delivered, the oldest of them, and the jobs that are parked.
/// </summary>
// See ADR-1558.
[PublicAPI]
public sealed record DispatchBacklog
{
    /// <summary>
    /// Gets the number of jobs that are pending, whether due or waiting out a back-off.
    /// </summary>
    public required long Pending { get; init; }

    /// <summary>
    /// Gets how long the oldest pending job has existed, on the store's clock, or <see langword="null"/> when no job is
    /// pending.
    /// </summary>
    public required TimeSpan? OldestPendingAge { get; init; }

    /// <summary>
    /// Gets the number of jobs that are parked.
    /// </summary>
    public required long Parked { get; init; }
}
