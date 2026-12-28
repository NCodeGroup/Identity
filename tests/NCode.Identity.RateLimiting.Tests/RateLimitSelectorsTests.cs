// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class RateLimitSelectorsTests : BaseTests
{
    #region Scaffolding

    private static RateLimitContext CreateContext(string? remoteAddress)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = remoteAddress is null
            ? null
            : IPAddress.Parse(remoteAddress);
        return new RateLimitContext { HttpContext = httpContext, Surface = "surface" };
    }

    #endregion

    #region RemoteAddress Tests

    [Fact]
    public void RemoteAddress_WhenTheRequestHasNoRemoteAddress_ReturnsNull()
    {
        var context = CreateContext(remoteAddress: null);

        var actual = RateLimitSelectors.RemoteAddress(context);

        Assert.Null(actual);
    }

    [Fact]
    public void RemoteAddress_WhenTheAddressIsIPv4_ReturnsTheAddress()
    {
        var context = CreateContext("192.0.2.1");

        var actual = RateLimitSelectors.RemoteAddress(context);

        Assert.Equal("192.0.2.1", actual);
    }

    [Fact]
    public void RemoteAddress_WhenTheAddressIsIPv4MappedIPv6_ReturnsTheIPv4Address()
    {
        var context = CreateContext("::ffff:192.0.2.1");

        var actual = RateLimitSelectors.RemoteAddress(context);

        Assert.Equal("192.0.2.1", actual);
    }

    [Fact]
    public void RemoteAddress_WhenTheAddressIsIPv6_ReturnsItsSlash64()
    {
        var context = CreateContext("2001:db8:1:2:3:4:5:6");

        var actual = RateLimitSelectors.RemoteAddress(context);

        Assert.Equal("2001:db8:1:2::/64", actual);
    }

    #endregion
}
