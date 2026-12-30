// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Represents a job that an <see cref="IDispatchJobStore"/> claimed for a drainer.
/// </summary>
// See ADR-1558.
[PublicAPI]
public sealed record ClaimedDispatchJob
{
    /// <summary>
    /// Gets the claimed job.
    /// </summary>
    public required DispatchJobRecord Job { get; init; }

    /// <summary>
    /// Gets the one-based attempt that this claim starts.
    /// </summary>
    public required int Attempt { get; init; }

    /// <summary>
    /// Gets the token of the claim, which each outcome of the job must present.
    /// </summary>
    public required Guid ClaimToken { get; init; }
}
