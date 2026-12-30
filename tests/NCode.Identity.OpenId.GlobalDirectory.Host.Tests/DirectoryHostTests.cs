// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.AspNetCore;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.OpenId.GlobalDirectory.Host.Tests;

public sealed class DirectoryHostTests
{
    private static Uri BaseAddress { get; } = new("https://localhost:5005/");

    private static HttpClient CreateClient(DirectoryHostFactory factory) =>
        factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = BaseAddress,
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

    #region Liveness Tests

    [Fact]
    public async Task GetLive_WhenTheHostRuns_ReturnsOk()
    {
        await using var factory = new DirectoryHostFactory();
        using var client = CreateClient(factory);

        using var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetLive_WhenTheHostAnswers_SendsNoServerHeader()
    {
        await using var factory = new DirectoryHostFactory();
        using var client = CreateClient(factory);
        var options = factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        using var response = await client.GetAsync("/health/live");

        Assert.False(options.AddServerHeader);
        Assert.False(response.Headers.Contains("Server"));
    }

    #endregion

    #region Readiness Tests

    [Fact]
    public async Task GetReady_AfterTheAnchorInitializes_ReturnsOk()
    {
        await using var factory = new DirectoryHostFactory();
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(HealthProbeDefaults.ReadinessPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    #endregion

    #region Coordination Tests

    [Fact]
    public async Task Coordination_WhenTheHostStarts_HoldsASessionInItsCluster()
    {
        var timeout = TimeSpan.FromSeconds(30);
        using var cancellation = new CancellationTokenSource(timeout);
        await using var factory = new DirectoryHostFactory();

        var sessionService = factory.Services.GetRequiredService<IHostSessionService>();
        await sessionService.WaitForSessionAsync(cancellation.Token);
        var options = factory
            .Services.GetRequiredService<IOptions<CoordinationHostOptions>>()
            .Value;

        Assert.Equal(HostSessionState.Active, sessionService.State);
        Assert.Equal("directory", options.Cluster);
    }

    #endregion

    #region Services Tests

    [Fact]
    public async Task Services_WhenTheHostStarts_RegistersNoDataProtection()
    {
        // The directory protects nothing that outlives the pod, so it carries no Data Protection key ring (issue #920).
        await using var factory = new DirectoryHostFactory();

        var services = factory.Services;

        Assert.Null(services.GetService<IDataProtectionProvider>());
        Assert.Null(services.GetService<IKeyManager>());
    }

    #endregion

    #region Tenant Tests

    [Fact]
    public async Task GetTenant_WithoutABearerToken_ReturnsUnauthorized()
    {
        await using var factory = new DirectoryHostFactory();
        using var client = CreateClient(factory);

        using var response = await client.GetAsync("/directory/v1/tenants/acme");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    #endregion

    #region Endpoints Tests

    [Fact]
    public async Task Endpoints_InTheHost_LimitEveryDirectoryRouteByTheDirectorySurface()
    {
        await using var factory = new DirectoryHostFactory();

        var routes = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint =>
                endpoint.RoutePattern.RawText?.StartsWith("directory/v1/", StringComparison.Ordinal)
                == true
            )
            .ToList();

        Assert.NotEmpty(routes);
        Assert.All(routes, endpoint => Assert.Equal("directory", endpoint.RateLimiting?.Surface));
    }

    [Fact]
    public async Task Endpoints_InTheHost_OptOutOnlyTheHealthProbes()
    {
        await using var factory = new DirectoryHostFactory();

        var optedOut = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RateLimiting is not { Surface: not null })
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(["/health/live", "/health/ready"], optedOut);
    }

    [Fact]
    public async Task Endpoints_InTheHost_NameOnlyARegisteredSurface()
    {
        await using var factory = new DirectoryHostFactory();
        var surfaces = factory
            .Services.GetServices<IRateLimitSurface>()
            .Select(surface => surface.Name)
            .ToHashSet(StringComparer.Ordinal);

        var unregistered = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.Where(endpoint =>
                endpoint.RateLimiting?.Surface is { } surface && !surfaces.Contains(surface)
            )
            .Select(endpoint => endpoint.DisplayName ?? "(unnamed)")
            .ToList();

        Assert.Empty(unregistered);
    }

    #endregion

    #region Rate Limit Options Tests

    [Fact]
    public async Task StartAsync_WhenALimitNamesNoDirectoryLimit_RefusesToStart()
    {
        await using var host = new DirectoryHostFactory();
        await using var factory = host.WithWebHostBuilder(builder =>
            builder.UseSetting("RateLimiting:Limits:directory_adress", "100")
        );

        var exception = Assert.Throws<OptionsValidationException>(() => factory.Services);

        Assert.Equal(
            "'RateLimiting:Limits:directory_adress' names no registered rate limit; the registered rate limits are "
                + "directory_address, directory_client.",
            exception.Message
        );
    }

    #endregion
}
