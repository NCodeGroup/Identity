// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

public sealed class CoordinationHelpersTests
{
    #region TenantKeyspaces Tests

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

    #region CoordinationKeys Tests

    [Fact]
    public void Create_KeysThePurposeAndABoundedDigest()
    {
        var keyspace = new Keyspace("openid", "tenant-1");
        var jti = new string('a', 1000);

        var key = CoordinationKeys.Create(keyspace, "dpop-jti", "thumbprint", jti);

        Assert.Equal(keyspace, key.Keyspace);
        Assert.Equal(2, key.Segments.Length);
        Assert.Equal("dpop-jti", key.Segments[0].Text);
        Assert.Equal(43, key.Segments[1].Text?.Length);
    }

    [Fact]
    public void Create_KeepsDistinctComponentListsDistinct()
    {
        var keyspace = new Keyspace("openid", "tenant-1");

        var first = CoordinationKeys.Create(keyspace, "dpop-jti", "a:b", "c");
        var second = CoordinationKeys.Create(keyspace, "dpop-jti", "a", "b:c");

        Assert.NotEqual(first, second);
    }

    #endregion
}
