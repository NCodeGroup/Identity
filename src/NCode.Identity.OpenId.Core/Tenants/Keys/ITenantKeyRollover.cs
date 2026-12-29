// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// Applies a <see cref="TenantKeyRolloverPlan"/> to a tenant's keys, or to the keys of one of its resource servers, in
/// the caller's unit of work: generates, activates, retires, extends and removes keys through the tenant store or the
/// resource server store, and describes each change as an audit event. The caller commits the unit of work and
/// publishes the events once it has, so the audit trail never records a change a lost race discarded.
/// </summary>
// See ADR-1404.
internal interface ITenantKeyRollover
{
    /// <summary>
    /// Applies the plan to the tenant's keys.
    /// </summary>
    /// <param name="tenantStore">The tenant store of the caller's unit of work.</param>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <param name="held">The secrets the tenant holds, as the plan was made from.</param>
    /// <param name="plan">The plan to apply.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the secrets the
    /// tenant holds once the plan is applied and the audit event of each change.</returns>
    ValueTask<TenantKeyRolloverResult> ApplyAsync(
        ITenantStore tenantStore,
        string tenantId,
        IReadOnlyCollection<PersistedSecret> held,
        TenantKeyRolloverPlan plan,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Applies the plan to the keys of one of the tenant's resource servers.
    /// </summary>
    /// <param name="resourceServerStore">The resource server store of the caller's unit of work.</param>
    /// <param name="tenantId">The identifier of the tenant that owns the resource server.</param>
    /// <param name="resourceServerId">The identifier of the resource server.</param>
    /// <param name="held">The secrets the resource server holds, as the plan was made from.</param>
    /// <param name="plan">The plan to apply.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the secrets the
    /// resource server holds once the plan is applied and the audit event of each change.</returns>
    ValueTask<TenantKeyRolloverResult> ApplyToResourceServerAsync(
        IResourceServerStore resourceServerStore,
        string tenantId,
        string resourceServerId,
        IReadOnlyCollection<PersistedSecret> held,
        TenantKeyRolloverPlan plan,
        CancellationToken cancellationToken
    );
}
