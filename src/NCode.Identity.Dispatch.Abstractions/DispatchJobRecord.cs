// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Represents a pending job as an <see cref="IDispatchJobStore"/> stores it: its registered kind's name, never a CLR
/// type name, its owner and its payload as an envelope that <see cref="IDispatchPayloadProtector"/> protects.
/// </summary>
// See ADR-1558.
[PublicAPI]
public sealed record DispatchJobRecord
{
    /// <summary>
    /// Gets the identifier of the job, a UUIDv7 that <c>ISurrogateKeyGenerator</c> mints, which is also the item id of
    /// its payload's protection and the <see cref="DispatchContext.DispatchId"/> of each attempt.
    /// </summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Gets the name of the job's registered <see cref="DispatchJobKind"/>.
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// Gets the identifier of the tenant that owns the job, or <see langword="null"/> for a job of the platform.
    /// </summary>
    public string? TenantId { get; init; }

    /// <summary>
    /// Gets the job's serialized payload, protected under its owner's master key.
    /// </summary>
    public required string ProtectedPayload { get; init; }

    /// <summary>
    /// Gets the scheduling and retry hints the job was dispatched with.
    /// </summary>
    public required DispatchOptions Options { get; init; }

    /// <summary>
    /// Gets when the job's first attempt is due.
    /// </summary>
    public required DateTimeOffset DueWhen { get; init; }

    /// <summary>
    /// Gets when the job was dispatched.
    /// </summary>
    public required DateTimeOffset CreatedWhen { get; init; }
}
