// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using NCode.Coordination;
using NCode.Identity.RateLimiting.Options;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class DefaultHostRateLimitScopeProviderTests : BaseTests
{
    private static CoordinationHostOptions HostOptions { get; } = new() { Cluster = "cluster" };

    private static HostRateLimitSurface[] HostSurfaces { get; } =
    [new() { Name = "surface" }, new() { Name = "first" }, new() { Name = "second" }];

    #region Scaffolding

    private static DefaultHostRateLimitScopeProvider CreateProvider(
        CoordinationHostOptions hostOptions,
        RateLimitingOptions options
    ) =>
        new(
            Microsoft.Extensions.Options.Options.Create(hostOptions),
            Microsoft.Extensions.Options.Options.Create(options),
            HostSurfaces,
            NullLogger<HostRateLimitScope>.Instance
        );

    private static RateLimitDescriptor CreateDescriptor(string name) =>
        new()
        {
            Name = name,
            Surfaces = ["surface"],
            Stage = RateLimitStages.Request,
            Window = TimeSpan.FromMinutes(1),
            DefaultLimit = 100,
            PartitionValueSelector = static _ => string.Empty,
        };

    #endregion

    #region GetScope Tests

    [Fact]
    public void GetScope_Always_CountsInTheHostsKeyspaceFollowedByTheRateLimitSegment()
    {
        var provider = CreateProvider(HostOptions, new RateLimitingOptions());

        var scope = provider.GetScope("surface");

        var expected = new Keyspace(
            "cluster",
            [.. HostOptions.KeyspaceSegments, DefaultHostRateLimitScopeProvider.KeyspaceSegment]
        );
        Assert.Equal(expected, scope.Keyspace);
    }

    [Fact]
    public void GetScope_Always_ReadsTheLimitsTheOptionsSet()
    {
        var options = new RateLimitingOptions { Limits = { ["limit"] = 3 } };
        var provider = CreateProvider(HostOptions, options);
        var descriptor = CreateDescriptor("limit");

        var scope = provider.GetScope("surface");

        Assert.Equal(new RateLimitAllowance(3, 0), scope.GetAllowance(descriptor));
    }

    [Fact]
    public void GetScope_WhenTheOptionsChangeAfterwards_KeepsTheLimitsTheProviderWasCreatedWith()
    {
        var options = new RateLimitingOptions { Limits = { ["limit"] = 3 } };
        var provider = CreateProvider(HostOptions, options);
        options.Limits["limit"] = 9;

        var scope = provider.GetScope("surface");

        Assert.Equal(new RateLimitAllowance(3, 0), scope.GetAllowance(CreateDescriptor("limit")));
    }

    [Fact]
    public void GetScope_Always_ScopesTheSurfaceItNames()
    {
        var provider = CreateProvider(HostOptions, new RateLimitingOptions());

        var scope = provider.GetScope("surface");

        var hostScope = Assert.IsType<HostRateLimitScope>(scope);
        Assert.Equal("surface", hostScope.Surface);
    }

    [Fact]
    public void GetScope_ForTheSameSurfaceAgain_ReturnsTheScopeItCreated()
    {
        var provider = CreateProvider(HostOptions, new RateLimitingOptions());

        var first = provider.GetScope("surface");
        var second = provider.GetScope("surface");

        Assert.Same(first, second);
    }

    [Fact]
    public void GetScope_ForAnotherSurface_ReturnsAScopeOfItsOwn()
    {
        var provider = CreateProvider(HostOptions, new RateLimitingOptions());

        var first = provider.GetScope("first");
        var second = provider.GetScope("second");

        Assert.NotSame(first, second);
        Assert.Equal("second", Assert.IsType<HostRateLimitScope>(second).Surface);
    }

    [Fact]
    public void GetScope_WhenNoHostSurfaceOfTheNameIsRegistered_ThrowsNamingTheSurface()
    {
        var provider = CreateProvider(HostOptions, new RateLimitingOptions());

        var exception = Assert.Throws<InvalidOperationException>(() => provider.GetScope("openid"));

        Assert.Contains("'openid'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void GetScope_WhenTheSurfaceIsBlank_Throws(string surface)
    {
        var provider = CreateProvider(HostOptions, new RateLimitingOptions());

        Assert.Throws<ArgumentException>(() => provider.GetScope(surface));
    }

    #endregion
}
