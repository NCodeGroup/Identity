// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Management.RateLimiting;

public sealed class ManagementRateLimitDescriptorDataSourceTests
{
    #region Scaffolding

    private static RateLimitDescriptor GetDescriptor(string name) =>
        Assert.Single(
            new ManagementRateLimitDescriptorDataSource().Collection,
            descriptor => descriptor.Name == name
        );

    private static RateLimitContext CreateContext(object? subject = null)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        return new RateLimitContext
        {
            HttpContext = httpContext,
            Surface = ManagementRateLimits.Surface,
            Subject = subject,
        };
    }

    #endregion

    #region Collection Tests

    [Fact]
    public void Collection_Always_HoldsTheAddressAndThePrincipalLimitsOfTheApiSurface()
    {
        var descriptors = new ManagementRateLimitDescriptorDataSource().Collection.ToList();

        Assert.Equal(
            [ManagementRateLimits.Address, ManagementRateLimits.Principal],
            descriptors.Select(descriptor => descriptor.Name)
        );
        Assert.All(
            descriptors,
            descriptor =>
            {
                Assert.Equal(ManagementRateLimits.Surface, Assert.Single(descriptor.Surfaces));
                Assert.Equal(TimeSpan.FromMinutes(1), descriptor.Window);
                Assert.True(descriptor.IsSliding);
            }
        );
    }

    [Fact]
    public void Collection_Always_JudgesTheAddressLimitAtTheRequestStageByRemoteAddress()
    {
        var descriptor = GetDescriptor(ManagementRateLimits.Address);

        Assert.Equal(RateLimitStages.Request, descriptor.Stage);
        Assert.Equal(1200, descriptor.DefaultLimit);
        Assert.Same(RateLimitSelectors.RemoteAddress, descriptor.PartitionValueSelector);
    }

    [Fact]
    public void Collection_Always_JudgesThePrincipalLimitAtTheAuthenticatedStage()
    {
        var descriptor = GetDescriptor(ManagementRateLimits.Principal);

        Assert.Equal(RateLimitStages.Authenticated, descriptor.Stage);
        Assert.Equal(600, descriptor.DefaultLimit);
    }

    #endregion

    #region SelectPrincipal Tests

    [Fact]
    public void SelectPrincipal_WhenTheCallerHasASubject_ReturnsTheSubject()
    {
        var caller = new ClaimsPrincipal(
            new ClaimsIdentity([new Claim("sub", "principal-1")], "Bearer")
        );

        var partition = ManagementRateLimitDescriptorDataSource.SelectPrincipal(
            CreateContext(caller)
        );

        Assert.Equal("principal-1", partition);
    }

    [Fact]
    public void SelectPrincipal_WhenTheCallerHasNoSubject_ReturnsNull()
    {
        var caller = new ClaimsPrincipal(new ClaimsIdentity("Bearer"));

        var partition = ManagementRateLimitDescriptorDataSource.SelectPrincipal(
            CreateContext(caller)
        );

        Assert.Null(partition);
    }

    [Fact]
    public void SelectPrincipal_WhenTheStageNamesNoCaller_ReturnsNull()
    {
        var partition = ManagementRateLimitDescriptorDataSource.SelectPrincipal(CreateContext());

        Assert.Null(partition);
    }

    #endregion
}
