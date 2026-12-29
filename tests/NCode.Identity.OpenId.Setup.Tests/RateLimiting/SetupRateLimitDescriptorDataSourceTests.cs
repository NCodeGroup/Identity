// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using Microsoft.AspNetCore.Http;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Setup.RateLimiting;

public sealed class SetupRateLimitDescriptorDataSourceTests
{
    #region Collection Tests

    [Fact]
    public void Collection_Always_HoldsTheSetupAttemptsLimitOfTheSetupSurface()
    {
        var descriptor = Assert.Single(new SetupRateLimitDescriptorDataSource().Collection);

        Assert.Equal("setup_attempts", descriptor.Name);
        Assert.Equal("setup", Assert.Single(descriptor.Surfaces));
        Assert.Equal(RateLimitStages.Request, descriptor.Stage);
    }

    [Fact]
    public void Collection_Always_CountsTenAttemptsInAFixedMinute()
    {
        var descriptor = Assert.Single(new SetupRateLimitDescriptorDataSource().Collection);

        Assert.Equal(TimeSpan.FromMinutes(1), descriptor.Window);
        Assert.False(descriptor.IsSliding);
        Assert.Equal(10, descriptor.DefaultLimit);
        Assert.Equal(SetupDefaults.SetupAttemptsPerMinute, descriptor.DefaultLimit);
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")]
    public void Collection_Always_CountsAnAttemptByItsRemoteAddressAndAnIpv6AddressByItsSlash64(
        string remoteAddress,
        string expected
    )
    {
        var descriptor = Assert.Single(new SetupRateLimitDescriptorDataSource().Collection);
        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);

        var partition = descriptor.PartitionValueSelector(
            new RateLimitContext { HttpContext = httpContext, Surface = SetupRateLimits.Surface }
        );

        Assert.Equal(expected, partition);
    }

    [Fact]
    public void Collection_WhenTheRequestHasNoRemoteAddress_CountsItsAttemptInTheUnknownPartition()
    {
        var descriptor = Assert.Single(new SetupRateLimitDescriptorDataSource().Collection);
        var httpContext = new DefaultHttpContext();

        var partition = descriptor.PartitionValueSelector(
            new RateLimitContext { HttpContext = httpContext, Surface = SetupRateLimits.Surface }
        );

        Assert.Null(httpContext.Connection.RemoteIpAddress);
        Assert.Equal("unknown", partition);
        Assert.Equal(SetupRateLimitDescriptorDataSource.UnknownAddressPartition, partition);
    }

    #endregion
}
