// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;
using NCode.Identity.Coordination;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

public sealed class CoordinationKeyspacesTests
{
    #region ForTenant Tests

    [Fact]
    public void ForTenant_HostWithSegments_AppendsTheTenantToThem()
    {
        var hostOptions = new CoordinationHostOptions { Cluster = "openid" };
        hostOptions.KeyspaceSegments.Add("eu");
        var expected = new Keyspace("openid", "eu", "tenant-1");

        var keyspace = CoordinationKeyspaces.ForTenant(hostOptions, "tenant-1");

        Assert.Equal(expected, keyspace);
    }

    [Fact]
    public void ForTenant_EmptyTenantId_Throws()
    {
        var hostOptions = new CoordinationHostOptions { Cluster = "openid" };

        Assert.Throws<ArgumentException>(() => CoordinationKeyspaces.ForTenant(hostOptions, ""));
    }

    #endregion
}
