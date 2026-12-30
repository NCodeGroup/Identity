// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Management.Contracts.Dispatch;

/// <summary>
/// Represents a parked dispatch job: what the job is and why it parked. A job's payload never leaves the cell, so no
/// response carries it.
/// </summary>
// See ADR-1558.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class DispatchJobResource
{
    /// <summary>
    /// Gets the opaque identifier that names the job to the cell that listed it.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Gets the name of the job's kind.
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// Gets the identifier of the tenant that owns the job, or <c>null</c> for a platform job.
    /// </summary>
    public string? TenantId { get; init; }

    /// <summary>
    /// Gets the number of attempts that were made before the job parked.
    /// </summary>
    public required int Attempts { get; init; }

    /// <summary>
    /// Gets the full name of the exception type that failed the last attempt, or <c>null</c> when none was recorded.
    /// </summary>
    public string? LastFailureType { get; init; }

    /// <summary>
    /// Gets the event id of the log entry that describes the last failure, or <c>null</c> when none was recorded.
    /// </summary>
    public int? LastFailureEventId { get; init; }

    /// <summary>
    /// Gets the instant at which the job was written.
    /// </summary>
    public required DateTimeOffset CreatedWhen { get; init; }

    /// <summary>
    /// Gets the instant at which the job parked.
    /// </summary>
    public required DateTimeOffset ParkedWhen { get; init; }
}
