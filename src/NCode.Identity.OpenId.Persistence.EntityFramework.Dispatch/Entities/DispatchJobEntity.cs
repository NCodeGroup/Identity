// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Persistence.EntityFramework.Entities;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch.Entities;

/// <summary>
/// Represents an entity framework data contract for a dispatched job that the outbox dispatcher has written and a
/// drainer delivers under an expiring claim.
/// </summary>
/// <remarks>
/// This entity is intentionally not tenant-scoped: platform jobs have no tenant, and only the drainer reads across
/// owners. It is an <see cref="ISupportOptionalTenantEntity"/>, so removing a tenant removes its jobs. The payload is
/// an envelope that the dispatch payload protector produced.
/// </remarks>
// See ADR-1558.
[Index(nameof(State), nameof(DueWhen))]
[Index(nameof(State), nameof(CompletedWhen))]
[Index(nameof(State), nameof(CreatedWhen))]
internal sealed class DispatchJobEntity : ISupportOptionalTenantEntity
{
    /// <summary>
    /// Gets the identifier of the job, which is the primary key.
    /// </summary>
    [Key]
    public Guid Id { get; init; }

    /// <summary>
    /// Gets the name of the job's kind.
    /// </summary>
    [Unicode(false)]
    [MaxLength(DispatchJobKind.MaxNameLength)]
    public required string Kind { get; init; }

    /// <summary>
    /// Gets the identifier of the tenant that owns the job, or <see langword="null"/> for a platform job.
    /// </summary>
    [Unicode(false)]
    [MaxLength(MaxLengths.ResourceId)]
    public string? TenantId { get; init; }

    /// <summary>
    /// Gets or sets the protected payload of the job, or <see langword="null"/> once the job is delivered.
    /// </summary>
    public string? ProtectedPayload { get; set; }

    /// <summary>
    /// Gets or sets the state of the job, one of the <see cref="DispatchJobStates"/> values.
    /// </summary>
    [Unicode(false)]
    [MaxLength(DispatchJobStates.MaxLength)]
    public required string State { get; set; }

    /// <summary>
    /// Gets or sets the number of attempts that claims have started.
    /// </summary>
    public int Attempts { get; set; }

    /// <summary>
    /// Gets the number of attempts after which the job is parked.
    /// </summary>
    public int MaxAttempts { get; init; }

    /// <summary>
    /// Gets the delay that follows the first failed attempt.
    /// </summary>
    public TimeSpan InitialBackoff { get; init; }

    /// <summary>
    /// Gets the factor by which the delay grows after each failed attempt.
    /// </summary>
    public double BackoffFactor { get; init; }

    /// <summary>
    /// Gets the longest delay between two attempts.
    /// </summary>
    public TimeSpan MaxBackoff { get; init; }

    /// <summary>
    /// Gets or sets the instant at which the next attempt is due.
    /// </summary>
    public DateTimeOffset DueWhen { get; set; }

    /// <summary>
    /// Gets or sets the owner of the claim that holds the job.
    /// </summary>
    [Unicode(false)]
    [MaxLength(DispatchJobClaim.MaxOwnerLength)]
    public string? ClaimOwner { get; set; }

    /// <summary>
    /// Gets or sets the token of the claim that holds the job.
    /// </summary>
    public Guid? ClaimToken { get; set; }

    /// <summary>
    /// Gets or sets the instant at which the claim expires.
    /// </summary>
    public DateTimeOffset? ClaimExpiresWhen { get; set; }

    /// <summary>
    /// Gets or sets the type name of the exception that failed the last attempt.
    /// </summary>
    [Unicode(false)]
    [MaxLength(300)]
    public string? LastFailureType { get; set; }

    /// <summary>
    /// Gets or sets the event identifier of the log entry that describes the last failure.
    /// </summary>
    public int? LastFailureEventId { get; set; }

    /// <summary>
    /// Gets the instant at which the job was written.
    /// </summary>
    public DateTimeOffset CreatedWhen { get; init; }

    /// <summary>
    /// Gets or sets the instant at which the job was delivered or parked.
    /// </summary>
    public DateTimeOffset? CompletedWhen { get; set; }
}
