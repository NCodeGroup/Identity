// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Represents a drainer's request to claim due jobs from an <see cref="IDispatchJobStore"/>.
/// </summary>
// See ADR-1558.
[PublicAPI]
public sealed record DispatchJobClaim
{
    /// <summary>
    /// The maximum length of <see cref="Owner"/>.
    /// </summary>
    public const int MaxOwnerLength = 200;

    /// <summary>
    /// Gets the name of the drainer that claims the jobs.
    /// </summary>
    public required string Owner { get; init; }

    /// <summary>
    /// Gets the random token that identifies this claim, which each outcome of a claimed job must present.
    /// </summary>
    public required Guid Token { get; init; }

    /// <summary>
    /// Gets how long the claim lasts, measured on the database's clock.
    /// </summary>
    public required TimeSpan Duration { get; init; }

    /// <summary>
    /// Gets the names of the <see cref="DispatchJobKind"/>s the drainer can run.
    /// </summary>
    public required IReadOnlyCollection<string> Kinds { get; init; }

    /// <summary>
    /// Gets the maximum number of jobs to claim.
    /// </summary>
    public required int Limit { get; init; }
}
