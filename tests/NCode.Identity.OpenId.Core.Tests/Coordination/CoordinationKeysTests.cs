// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.SharedState;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

public sealed class CoordinationKeysTests
{
    #region Create Tests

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

    [Fact]
    public void Create_DigestsTheComponentsAsExpiringKeysDoes()
    {
        var keyspace = new Keyspace("openid", "tenant-1");
        var expiringKey = ExpiringKeys.Create("dpop-jti", "tenant-1", "thumbprint", "jti-1");
        var expectedDigest = expiringKey[(expiringKey.LastIndexOf(':') + 1)..];

        var key = CoordinationKeys.Create(keyspace, "dpop-jti", "thumbprint", "jti-1");

        Assert.Equal(expectedDigest, key.Segments[1].Text);
    }

    #endregion
}
