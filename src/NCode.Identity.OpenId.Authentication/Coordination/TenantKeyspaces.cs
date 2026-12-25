// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Coordination;

namespace NCode.Identity.OpenId.Authentication.Coordination;

/// <summary>
/// Provides the coordination keyspace that holds one tenant's state: the host's keyspace, which
/// <see cref="CoordinationHostOptions"/> names, followed by the tenant's identifier. Keying each tenant in its own
/// keyspace keeps one tenant's records from meeting another's on a provider every tenant shares.
/// </summary>
internal sealed class TenantKeyspaces(IOptions<CoordinationHostOptions> hostOptions)
{
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;

    /// <summary>
    /// Gets the keyspace of a tenant.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <returns>The host's keyspace with the tenant's identifier as its last segment.</returns>
    public Keyspace ForTenant(string tenantId)
    {
        var options = HostOptions.Value;
        return new Keyspace(options.Cluster, [.. options.KeyspaceSegments, tenantId]);
    }
}
