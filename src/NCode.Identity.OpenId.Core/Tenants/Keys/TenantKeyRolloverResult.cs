// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// The outcome of applying a <see cref="TenantKeyRolloverPlan"/> to a tenant's keys in the caller's unit of work: the
/// keys the tenant holds once the plan is applied, the keys the plan removed, the keys the plan generated, and the
/// audit event of each change, which the caller publishes once the unit of work has committed, so the audit trail never
/// records a change a lost race discarded.
/// </summary>
// See ADR-1404.
internal sealed class TenantKeyRolloverResult
{
    /// <summary>
    /// Gets the secrets the tenant holds once the plan is applied.
    /// </summary>
    public required IReadOnlyCollection<PersistedSecret> Secrets { get; init; }

    /// <summary>
    /// Gets the audit event of each change the plan made, in the order the changes were made.
    /// </summary>
    public required IReadOnlyList<TenantKeyAuditEvent> AuditEvents { get; init; }

    /// <summary>
    /// Gets the secrets the plan removed from the tenant, which the caller hands to the remote secret destroyer once
    /// its unit of work has committed.
    /// </summary>
    public required IReadOnlyList<PersistedSecret> RemovedSecrets { get; init; }

    /// <summary>
    /// Gets the secrets the plan generated, which the caller hands to the remote secret destroyer when its unit of work
    /// fails before its commit or loses its commit to a concurrency conflict, since a remote one already exists in its
    /// key management service.
    /// </summary>
    public IReadOnlyList<PersistedSecret> GeneratedSecrets { get; init; } = [];
}
