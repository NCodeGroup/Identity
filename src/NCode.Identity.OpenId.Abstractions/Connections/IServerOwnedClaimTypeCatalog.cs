// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Answers which claim types the server owns: every registered <see cref="ServerOwnedClaimType"/> and the claim types
/// that carry a tenant's subject.
/// </summary>
// See ADR-1564.
[PublicAPI]
public interface IServerOwnedClaimTypeCatalog
{
    /// <summary>
    /// Gets every registered server-owned claim type. The claim types of a tenant's <c>subject_claim_types</c> setting
    /// are not among them, because they differ by tenant.
    /// </summary>
    IReadOnlyCollection<ServerOwnedClaimType> ClaimTypes { get; }

    /// <summary>
    /// Determines whether the server owns a claim type within a tenant: the claim type is registered, or the tenant's
    /// <c>subject_claim_types</c> setting lists it.
    /// </summary>
    /// <param name="claimType">The claim type to check, compared without regard to case.</param>
    /// <param name="settings">The effective settings of the tenant, or of one of its connections.</param>
    /// <returns><see langword="true"/> when the server owns the claim type; otherwise,
    /// <see langword="false"/>.</returns>
    bool IsServerOwned(string claimType, IReadOnlySettingCollection settings);

    /// <summary>
    /// Determines whether a local account of a tenant may hold a claim of a type: the server doesn't own the claim
    /// type, or its <see cref="ServerOwnedClaimType.CanLocalAccountHold"/> is set and the tenant's
    /// <c>subject_claim_types</c> setting doesn't list it.
    /// </summary>
    /// <param name="claimType">The claim type to check, compared without regard to case.</param>
    /// <param name="settings">The effective settings of the tenant, or of one of its connections.</param>
    /// <returns><see langword="true"/> when a local account may hold a claim of the type; otherwise,
    /// <see langword="false"/>.</returns>
    bool CanLocalAccountHold(string claimType, IReadOnlySettingCollection settings);
}
