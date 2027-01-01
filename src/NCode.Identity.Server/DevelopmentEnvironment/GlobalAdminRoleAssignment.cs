// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Cryptography;
using NCode.Identity.OpenId;
using NCode.Identity.OpenId.Management;
using NCode.Identity.OpenId.Management.Authorization;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;

namespace NCode.Identity.Server.DevelopmentEnvironment;

/// <summary>
/// Persists, for a principal that a development seeder owns, the <see cref="BuiltInRoles.GlobalAdmin"/> role assignment
/// at the platform node, which gives the principal every management authority.
/// </summary>
// See ADR-1417: authority is a persisted role assignment, never a role claim.
internal static class GlobalAdminRoleAssignment
{
    /// <summary>
    /// Ensures that a principal holds <see cref="BuiltInRoles.GlobalAdmin"/> at the platform node. The assignment is
    /// staged only when the principal does not hold it, so a seeder can call this on every run.
    /// </summary>
    /// <param name="store">The store of the unit of work the seeder runs in, in the scope of the control-plane
    /// tenant.</param>
    /// <param name="cryptoService">The service that generates the identifier of the assignment.</param>
    /// <param name="tenantId">The identifier of the control-plane tenant, where the assignment is read.</param>
    /// <param name="principalId">The identifier of the principal.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> for the operation.</param>
    /// <returns>A <see cref="ValueTask"/> that completes when the assignment is held or staged.</returns>
    public static async ValueTask EnsureAsync(
        IRoleAssignmentStore store,
        ICryptoService cryptoService,
        string tenantId,
        string principalId,
        CancellationToken cancellationToken
    )
    {
        var assignments = await store.GetByResourceAsync(
            ResourceNodeTypes.Platform,
            OpenIdConstants.PlatformResourceId,
            cancellationToken
        );
        var isAssigned = assignments.Any(assignment =>
            string.Equals(assignment.PrincipalId, principalId, StringComparison.Ordinal)
            && string.Equals(
                assignment.RoleName,
                BuiltInRoles.GlobalAdmin,
                StringComparison.Ordinal
            )
        );
        if (isAssigned)
        {
            return;
        }

        var assignment = new PersistedRoleAssignment
        {
            TenantId = tenantId,
            AssignmentId = cryptoService.GenerateResourceId(),
            PrincipalId = principalId,
            RoleName = BuiltInRoles.GlobalAdmin,
            ResourceType = ResourceNodeTypes.Platform,
            ResourceId = OpenIdConstants.PlatformResourceId,
            ConcurrencyToken = string.Empty,
        };
        await store.AddAsync(assignment, cancellationToken);
    }
}
