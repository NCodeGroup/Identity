// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// Describes a key the rollover generates: the key it is generated as, the instants of its lifecycle, why it is
/// generated and the component that manages it.
/// </summary>
// See ADR-1404.
internal readonly record struct TenantKeyGeneration
{
    /// <summary>
    /// Gets the key the generated key is generated as: its type, size, curve, algorithm, use and custody.
    /// </summary>
    public required TenantKeySpecification Specification { get; init; }

    /// <summary>
    /// Gets the instant the key starts to sign or encrypt.
    /// </summary>
    public required DateTimeOffset ActivatesWhen { get; init; }

    /// <summary>
    /// Gets the instant the key stops signing or encrypting.
    /// </summary>
    public required DateTimeOffset RetiresWhen { get; init; }

    /// <summary>
    /// Gets the instant the key expires and leaves the published key set.
    /// </summary>
    public required DateTimeOffset ExpiresWhen { get; init; }

    /// <summary>
    /// Gets why the key is generated: one of the values in <see cref="TenantKeyChangeReasons"/>.
    /// </summary>
    public required string Reason { get; init; }

    /// <summary>
    /// Gets the component that manages the generated key's lifecycle: one of the values in
    /// <see cref="SecretManagers"/>, or <see langword="null"/> for a key with no manager, which keeps the lifecycle
    /// this generation gives it; written to <see cref="PersistedSecret.ManagedBy"/>.
    /// </summary>
    public required string? ManagedBy { get; init; }
}
