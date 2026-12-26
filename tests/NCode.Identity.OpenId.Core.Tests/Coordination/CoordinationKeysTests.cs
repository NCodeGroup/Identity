// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using NCode.Coordination;
using NCode.Identity.Coordination;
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
    public void Create_DigestsTheLengthPrefixedComponents()
    {
        // The digest is the base64url SHA-256 of each component's UTF-8 bytes after its big-endian 32-bit length.
        var keyspace = new Keyspace("openid", "tenant-1");

        var key = CoordinationKeys.Create(keyspace, "dpop-jti", "thumbprint", "jti-1");

        Assert.Equal("6d3FJ2y2c-odEn9E4bsRp9hZOTf1riGu0yNI-mkR4Bo", key.Segments[1].Text);
    }

    [Fact]
    public void Create_ComponentWithALoneSurrogate_Throws()
    {
        var keyspace = new Keyspace("openid", "tenant-1");
        var loneSurrogate = "\uD800";

        Assert.Throws<EncoderFallbackException>(() =>
            CoordinationKeys.Create(keyspace, "dpop-jti", loneSurrogate)
        );
    }

    #endregion

    #region ComputeDigest Tests

    [Fact]
    public void ComputeDigest_IsTheDigestSegmentOfTheKey()
    {
        var keyspace = new Keyspace("openid", "tenant-1");

        var digest = CoordinationKeys.ComputeDigest("thumbprint", "jti-1");

        var key = CoordinationKeys.Create(keyspace, "dpop-jti", "thumbprint", "jti-1");
        Assert.Equal(key.Segments[1].Text, digest);
    }

    #endregion
}
