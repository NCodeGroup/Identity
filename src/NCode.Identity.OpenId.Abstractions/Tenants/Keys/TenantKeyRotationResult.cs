// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using JetBrains.Annotations;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// The outcome of a rotation of a tenant's key: its status and, for a rotated key, the successor and the rotated key as
/// the rotation changed it.
/// </summary>
// See ADR-1556.
[PublicAPI]
public sealed class TenantKeyRotationResult
{
    /// <summary>
    /// Gets the outcome of the rotation: one of the <see cref="TenantKeyRotationStatuses"/> names, or a name of a
    /// replacement of <see cref="ITenantKeyRotator"/>.
    /// </summary>
    public required string Status { get; init; }

    /// <summary>
    /// Gets the generated successor, or <see langword="null"/> when the key was not rotated.
    /// </summary>
    public PersistedSecret? Successor { get; init; }

    /// <summary>
    /// Gets the rotated key as the rotation changed it, or <see langword="null"/> when the rotation left it as it was,
    /// because it retires at or before the hand-over on its own, or the key was not rotated.
    /// </summary>
    public PersistedSecret? Rotated { get; init; }

    /// <summary>
    /// Gets the other keys the rotation retired at once: the rotated key's pending successors, as the rotation left
    /// them; empty when it retired none or the key was not rotated.
    /// </summary>
    public ImmutableArray<PersistedSecret> Retired { get; init; } = [];

    /// <summary>
    /// Gets a sentence that says why the key was not rotated, for a
    /// <see cref="TenantKeyRotationStatuses.NotRotatable"/> or <see cref="TenantKeyRotationStatuses.InvalidInstants"/>
    /// outcome, or <see langword="null"/> otherwise.
    /// </summary>
    public string? Problem { get; init; }
}
