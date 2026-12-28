// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// Describes a rotation an operator asks for: the key to rotate, the key its successor is generated as, the instants
/// the successor takes over and retires, and the component that manages the successor.
/// </summary>
// See ADR-1556.
internal readonly record struct TenantKeyRotation
{
    /// <summary>
    /// Gets the key to rotate, as the tenant holds it.
    /// </summary>
    public required PersistedSecret Secret { get; init; }

    /// <summary>
    /// Gets the key the rotated key was generated as, which its successor is generated as.
    /// </summary>
    public required TenantKeySpecification Specification { get; init; }

    /// <summary>
    /// Gets the instant the successor starts to sign or encrypt, and the rotated key stops doing so.
    /// </summary>
    public required DateTimeOffset ActivatesWhen { get; init; }

    /// <summary>
    /// Gets the instant the successor stops signing or encrypting.
    /// </summary>
    public required DateTimeOffset RetiresWhen { get; init; }

    /// <summary>
    /// Gets the retirement grace: how long a retired key stays published after it stops signing or encrypting.
    /// </summary>
    public required TimeSpan RetirementGrace { get; init; }

    /// <summary>
    /// Gets the component that manages the successor's lifecycle: one of the values in <see cref="SecretManagers"/>, or
    /// <see langword="null"/> for a successor with no manager, which keeps the lifecycle the rotation gives it.
    /// </summary>
    public required string? ManagedBy { get; init; }
}
