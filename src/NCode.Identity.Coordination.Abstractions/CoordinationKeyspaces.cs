// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Coordination;

namespace NCode.Identity.Coordination;

/// <summary>
/// Builds the coordination keyspaces the packages record in.
/// </summary>
// See ADR-1554.
[PublicAPI]
public static class CoordinationKeyspaces
{
    /// <summary>
    /// Builds the keyspace that holds one tenant's state: the host's cluster and keyspace segments, then the tenant's
    /// identifier, so one tenant's records never meet another's on a provider every tenant shares.
    /// </summary>
    /// <param name="hostOptions">The options that name the host's cluster and keyspace.</param>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <returns>The keyspace of the tenant.</returns>
    public static Keyspace ForTenant(CoordinationHostOptions hostOptions, string tenantId)
    {
        ArgumentNullException.ThrowIfNull(hostOptions);
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        return new Keyspace(hostOptions.Cluster, [.. hostOptions.KeyspaceSegments, tenantId]);
    }
}
