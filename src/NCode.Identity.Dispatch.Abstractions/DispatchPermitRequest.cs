// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Represents a drainer's request for a permit to deliver one job, which bounds how many jobs that share a resource run
/// at once across every node of the cell.
/// </summary>
// See ADR-1558.
[PublicAPI]
public sealed record DispatchPermitRequest
{
    /// <summary>
    /// Gets the scope of the bound, one of the <see cref="DispatchPermitScopes"/> values.
    /// </summary>
    public required string Scope { get; init; }

    /// <summary>
    /// Gets the name of the job kind the bound applies to, or <see langword="null"/> when the scope spans every kind.
    /// </summary>
    public string? Kind { get; init; }

    /// <summary>
    /// Gets the value the bound is keyed by: the concurrency key of the job, or the identifier of its tenant.
    /// </summary>
    public required string Key { get; init; }

    /// <summary>
    /// Gets the most jobs that may hold a permit for the resource at once. It is at least <c>1</c>.
    /// </summary>
    public required int Limit { get; init; }
}
