// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Represents why an attempt of a job failed, as an <see cref="IDispatchJobStore"/> records it: never an exception's
/// message, which may carry the job's payload.
/// </summary>
// See ADR-1558.
[PublicAPI]
public sealed record DispatchJobFailure
{
    /// <summary>
    /// Gets the full name of the exception's type.
    /// </summary>
    public required string ExceptionType { get; init; }

    /// <summary>
    /// Gets the event id of the log entry that recorded the failure.
    /// </summary>
    public required int EventId { get; init; }
}
