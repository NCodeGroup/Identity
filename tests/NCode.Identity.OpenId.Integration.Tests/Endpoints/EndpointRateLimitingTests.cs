// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

/// <summary>
/// Walks every endpoint each host maps and asserts that it is rate limited by a registered surface or opted out, so an
/// endpoint group mapped without either fails here.
/// </summary>
public sealed class EndpointRateLimitingTests
{
    #region Helpers

    // Each endpoint that names neither a surface nor the opt-out, or a surface no package registers, by its display
    // name.
    private static List<string> FindUnlimitedEndpoints<TEntryPoint>(
        WebApplicationFactory<TEntryPoint> factory
    )
        where TEntryPoint : class
    {
        var services = factory.Services;
        var surfaces = services
            .GetServices<IRateLimitSurface>()
            .Select(surface => surface.Name)
            .ToHashSet(StringComparer.Ordinal);

        return services
            .GetRequiredService<EndpointDataSource>()
            .Endpoints.Where(endpoint =>
                endpoint.RateLimiting is not { } metadata
                || (metadata.Surface is { } surface && !surfaces.Contains(surface))
            )
            .Select(endpoint => endpoint.DisplayName ?? "(unnamed)")
            .ToList();
    }

    #endregion

    #region Endpoints Tests

    [Fact]
    public async Task Endpoints_InTheOpenIdHost_AreEachLimitedByARegisteredSurfaceOrOptedOut()
    {
        await using var factory = new HostApplicationFactory();

        var unlimited = FindUnlimitedEndpoints(factory);

        Assert.Empty(unlimited);
    }

    [Fact]
    public async Task Endpoints_InTheOpenIdHost_LimitTheProtocolEndpointsByTheOpenIdSurface()
    {
        await using var factory = new HostApplicationFactory();

        var endpoints = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint =>
                endpoint.RoutePattern.RawText?.EndsWith(
                    OpenIdConstants.EndpointPaths.Token,
                    StringComparison.Ordinal
                ) == true
            )
            .ToList();

        var endpoint = Assert.Single(endpoints);
        Assert.Equal(OpenIdRateLimitSurfaces.OpenId, endpoint.RateLimiting?.Surface);
    }

    [Fact]
    public async Task Endpoints_InTheOpenIdHost_LimitTheManagementApiByTheApiSurface()
    {
        await using var factory = new HostApplicationFactory();

        var endpoints = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint =>
                endpoint.RoutePattern.RawText?.StartsWith("/api/", StringComparison.Ordinal) == true
            )
            .ToList();

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, endpoint => Assert.Equal("api", endpoint.RateLimiting?.Surface));
    }

    [Fact]
    public async Task Endpoints_InTheOpenIdHost_LimitTheInteractiveSurfaceByItsSurfaceAndOptOutItsBundleAssets()
    {
        await using var factory = new HostApplicationFactory();

        var endpoints = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint =>
                endpoint.RoutePattern.RawText?.StartsWith("/account", StringComparison.Ordinal)
                == true
            )
            .ToList();

        var assets = endpoints
            .Where(endpoint =>
                endpoint.RoutePattern.RawText?.StartsWith(
                    "/account/assets/",
                    StringComparison.Ordinal
                ) == true
            )
            .ToList();
        var pages = endpoints.Except(assets).ToList();
        Assert.NotEmpty(pages);
        Assert.All(
            pages,
            endpoint =>
                Assert.Equal(
                    OpenIdRateLimitSurfaces.InteractiveAuthentication,
                    endpoint.RateLimiting?.Surface
                )
        );
        var asset = Assert.Single(assets);
        Assert.Same(RateLimitingMetadata.Disabled, asset.RateLimiting);
    }

    [Fact]
    public async Task Endpoints_InTheOpenIdHost_LimitEverySetupRouteByTheSetupSurface()
    {
        await using var factory = new HostApplicationFactory();

        var endpoints = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint =>
                endpoint.RoutePattern.RawText?.StartsWith("/setup", StringComparison.Ordinal)
                == true
            )
            .ToList();

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, endpoint => Assert.Equal("setup", endpoint.RateLimiting?.Surface));
    }

    [Fact]
    public async Task Endpoints_InTheManagementConsoleHost_AreEachLimitedByARegisteredSurfaceOrOptedOut()
    {
        await using var factory = new ManagementConsoleApplicationFactory();

        var unlimited = FindUnlimitedEndpoints(factory);

        Assert.Empty(unlimited);
    }

    #endregion
}
