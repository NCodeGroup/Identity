// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

public sealed class TenantKeyspacesTests
{
    #region ForTenant Tests

    [Fact]
    public void ForTenant_AppendsTheTenantToTheHostKeyspace()
    {
        var hostOptions = new CoordinationHostOptions { Cluster = "openid" };
        hostOptions.KeyspaceSegments.Add("eu");
        var options = Options.Create(hostOptions);
        var keyspaces = new TenantKeyspaces(options);
        var expected = new Keyspace("openid", "eu", "tenant-1");

        var keyspace = keyspaces.ForTenant("tenant-1");

        Assert.Equal(expected, keyspace);
    }

    #endregion
}
