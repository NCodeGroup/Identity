// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Represents a parked job as an <see cref="IDispatchJobStore"/> lists it for an operator: what the job is and why it
/// parked, never its payload.
/// </summary>
// See ADR-1558.
[PublicAPI]
public sealed record ParkedDispatchJob
{
    /// <summary>
    /// Gets the identifier of the job.
    /// </summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Gets the name of the job's kind.
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// Gets the identifier of the tenant that owns the job, or <see langword="null"/> for a platform job.
    /// </summary>
    public string? TenantId { get; init; }

    /// <summary>
    /// Gets the number of attempts that claims started before the job parked.
    /// </summary>
    public required int Attempts { get; init; }

    /// <summary>
    /// Gets the failure of the attempt that parked the job, or <see langword="null"/> when none was recorded.
    /// </summary>
    public DispatchJobFailure? LastFailure { get; init; }

    /// <summary>
    /// Gets the instant at which the job was written.
    /// </summary>
    public required DateTimeOffset CreatedWhen { get; init; }

    /// <summary>
    /// Gets the instant at which the job parked.
    /// </summary>
    public required DateTimeOffset ParkedWhen { get; init; }
}
