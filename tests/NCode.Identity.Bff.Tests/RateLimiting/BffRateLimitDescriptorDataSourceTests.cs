// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using NCode.Identity.Bff.RateLimiting;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.Coordination;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.Bff.Tests.RateLimiting;

public sealed class BffRateLimitDescriptorDataSourceTests
{
    #region Scaffolding

    private static RateLimitDescriptor GetDescriptor(string name) =>
        Assert.Single(
            new BffRateLimitDescriptorDataSource().Collection,
            descriptor => descriptor.Name == name
        );

    private static RateLimitContext CreateContext(HttpContext httpContext) =>
        new() { HttpContext = httpContext, Surface = BffRateLimits.Surface };

    private static DefaultHttpContext CreateSignedInContext(string issuer, string subject)
    {
        var httpContext = new DefaultHttpContext();
        var metadata = new BffSessionMetadata { Issuer = issuer, Subject = subject };
        var feature = new BffSessionFeature(metadata, new ClaimsPrincipal());
        httpContext.Features.Set<IBffSessionFeature>(feature);
        return httpContext;
    }

    #endregion

    #region Collection Tests

    [Fact]
    public void Collection_Always_HoldsTheAddressAndTheUserLimitsOfTheBffSurfaceAtTheRequestStage()
    {
        var descriptors = new BffRateLimitDescriptorDataSource().Collection.ToList();

        Assert.Equal(
            [BffRateLimits.Address, BffRateLimits.User],
            descriptors.Select(descriptor => descriptor.Name)
        );
        Assert.All(
            descriptors,
            descriptor =>
            {
                Assert.Equal(BffRateLimits.Surface, Assert.Single(descriptor.Surfaces));
                Assert.Equal(RateLimitStages.Request, descriptor.Stage);
                Assert.Equal(TimeSpan.FromMinutes(1), descriptor.Window);
                Assert.True(descriptor.IsSliding);
            }
        );
    }

    [Fact]
    public void Collection_Always_CountsTheAddressLimitByRemoteAddressWithADefaultOf1200()
    {
        var descriptor = GetDescriptor(BffRateLimits.Address);

        Assert.Equal(1200, descriptor.DefaultLimit);
        Assert.Same(RateLimitSelectors.RemoteAddress, descriptor.PartitionValueSelector);
    }

    [Fact]
    public void Collection_Always_CountsTheUserLimitBySessionAfterTheAddressLimitWithADefaultOf600()
    {
        var address = GetDescriptor(BffRateLimits.Address);
        var user = GetDescriptor(BffRateLimits.User);

        Assert.Equal(600, user.DefaultLimit);
        Assert.True(address.Order < user.Order);
    }

    [Fact]
    public void Collection_WhenTheRequestHasNoRemoteAddress_LeavesItUncountedByTheAddressLimit()
    {
        var descriptor = GetDescriptor(BffRateLimits.Address);

        var partition = descriptor.PartitionValueSelector(CreateContext(new DefaultHttpContext()));

        Assert.Null(partition);
    }

    [Fact]
    public void Collection_WhenTheRequestHasARemoteAddress_CountsItByThatAddress()
    {
        var descriptor = GetDescriptor(BffRateLimits.Address);
        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");

        var partition = descriptor.PartitionValueSelector(CreateContext(httpContext));

        Assert.Equal("203.0.113.7", partition);
    }

    #endregion

    #region SelectUser Tests

    [Fact]
    public void SelectUser_WhenTheRequestHasASession_ReturnsTheDigestOfItsIssuerAndSubject()
    {
        var httpContext = CreateSignedInContext("https://id.example.com", "user-1");

        var partition = BffRateLimitDescriptorDataSource.SelectUser(CreateContext(httpContext));

        Assert.Equal(CoordinationKeys.ComputeDigest("https://id.example.com", "user-1"), partition);
    }

    [Fact]
    public void SelectUser_WhenTwoIssuersHaveTheSameSubject_ReturnsDifferentPartitions()
    {
        var first = CreateSignedInContext("https://id.example.com", "user-1");
        var second = CreateSignedInContext("https://other.example.com", "user-1");

        var firstPartition = BffRateLimitDescriptorDataSource.SelectUser(CreateContext(first));
        var secondPartition = BffRateLimitDescriptorDataSource.SelectUser(CreateContext(second));

        Assert.NotEqual(firstPartition, secondPartition);
    }

    [Fact]
    public void SelectUser_WhenTheRequestHasNoSession_ReturnsNull()
    {
        var partition = BffRateLimitDescriptorDataSource.SelectUser(
            CreateContext(new DefaultHttpContext())
        );

        Assert.Null(partition);
    }

    #endregion
}
