// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.OpenId.GlobalDirectory.Server.RateLimiting;

public sealed class DirectoryRateLimitDescriptorDataSourceTests
{
    #region Scaffolding

    /// <summary>
    /// Gets the descriptor of one of the directory's limits.
    /// </summary>
    /// <param name="name">The name of the limit.</param>
    /// <returns>The descriptor the data source holds for <paramref name="name"/>.</returns>
    private static RateLimitDescriptor GetDescriptor(string name) =>
        Assert.Single(
            new DirectoryRateLimitDescriptorDataSource().Collection,
            descriptor => descriptor.Name == name
        );

    /// <summary>
    /// Creates the context of a directory request whose stage names a subject.
    /// </summary>
    /// <param name="subject">The subject the stage names, or <see langword="null"/> for none.</param>
    /// <returns>The <see cref="RateLimitContext"/> of the request.</returns>
    private static RateLimitContext CreateContext(object? subject) =>
        new()
        {
            HttpContext = new DefaultHttpContext(),
            Surface = DirectoryRateLimits.Surface,
            Subject = subject,
        };

    #endregion

    #region Collection Property Tests

    [Fact]
    public void Collection_Always_HoldsTheAddressAndTheClientLimitsOfTheDirectorySurface()
    {
        var descriptors = new DirectoryRateLimitDescriptorDataSource().Collection.ToList();

        Assert.Equal(
            [DirectoryRateLimits.Address, DirectoryRateLimits.Client],
            descriptors.Select(descriptor => descriptor.Name)
        );
        Assert.All(
            descriptors,
            descriptor =>
            {
                Assert.Equal(DirectoryRateLimits.Surface, Assert.Single(descriptor.Surfaces));
                Assert.Equal(TimeSpan.FromMinutes(1), descriptor.Window);
                Assert.True(descriptor.IsSliding);
            }
        );
    }

    [Fact]
    public void Collection_Always_JudgesTheAddressLimitAtTheRequestStageByRemoteAddress()
    {
        var descriptor = GetDescriptor(DirectoryRateLimits.Address);

        Assert.Equal(RateLimitStages.Request, descriptor.Stage);
        Assert.Equal(6000, descriptor.DefaultLimit);
        Assert.Same(RateLimitSelectors.RemoteAddress, descriptor.PartitionValueSelector);
    }

    [Fact]
    public void Collection_Always_JudgesTheClientLimitAtTheAuthenticatedStage()
    {
        var descriptor = GetDescriptor(DirectoryRateLimits.Client);

        Assert.Equal(RateLimitStages.Authenticated, descriptor.Stage);
        Assert.Equal(3000, descriptor.DefaultLimit);
    }

    #endregion

    #region SelectClient Tests

    [Fact]
    public void SelectClient_WhenTheCallerHasAClientId_ReturnsTheClientId()
    {
        var claim = new Claim(DirectoryAuthenticationGate.ClientIdClaimType, "cell-a");
        var caller = new ClaimsPrincipal(new ClaimsIdentity([claim], "DirectoryBearer"));

        var partition = DirectoryRateLimitDescriptorDataSource.SelectClient(CreateContext(caller));

        Assert.Equal("cell-a", partition);
    }

    [Fact]
    public void SelectClient_WhenTheClientIdIsEmpty_ReturnsNull()
    {
        var claim = new Claim(DirectoryAuthenticationGate.ClientIdClaimType, string.Empty);
        var caller = new ClaimsPrincipal(new ClaimsIdentity([claim], "DirectoryBearer"));

        var partition = DirectoryRateLimitDescriptorDataSource.SelectClient(CreateContext(caller));

        Assert.Null(partition);
    }

    [Fact]
    public void SelectClient_WhenTheCallerHasNoClientId_ReturnsNull()
    {
        var caller = new ClaimsPrincipal(new ClaimsIdentity("DirectoryBearer"));

        var partition = DirectoryRateLimitDescriptorDataSource.SelectClient(CreateContext(caller));

        Assert.Null(partition);
    }

    [Fact]
    public void SelectClient_WhenTheStageNamesNoCaller_ReturnsNull()
    {
        var partition = DirectoryRateLimitDescriptorDataSource.SelectClient(CreateContext(null));

        Assert.Null(partition);
    }

    #endregion
}
