// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Represents the protected payload of a stored job that is pending or parked, as the master key rotation reads it to
/// rewrap the payload under its owner's active master key.
/// </summary>
// See ADR-1407 and ADR-1558.
[PublicAPI]
public sealed record DispatchJobPayload
{
    /// <summary>
    /// Gets the identifier of the job, which binds its envelope to it.
    /// </summary>
    public required Guid JobId { get; init; }

    /// <summary>
    /// Gets the job's payload, protected under its owner's master key.
    /// </summary>
    public required string ProtectedPayload { get; init; }
}
