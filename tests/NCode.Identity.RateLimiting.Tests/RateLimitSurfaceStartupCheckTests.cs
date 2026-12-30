// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NCode.Coordination;
using NCode.Identity.AspNetCore;
using NCode.Identity.Registration.AspNetCore;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class RateLimitSurfaceStartupCheckTests : BaseTests
{
    private const string RegisteredSurfaceName = "registered";

    private const string UnregisteredSurfaceName = "unregistered";

    #region Scaffolding

    private static DefaultRateLimitSurfaceCatalog CreateCatalog()
    {
        var keyspace = new Keyspace("test", "rate-limits");
        var scope = new TestRateLimitScope(keyspace, limit: 1);
        var surface = new TestRateLimitSurface(RegisteredSurfaceName, scope);
        return new DefaultRateLimitSurfaceCatalog([surface], []);
    }

    private static Endpoint CreateEndpoint(string displayName, params object[] metadata)
    {
        var collection = new EndpointMetadataCollection(metadata);
        return new Endpoint(null, collection, displayName);
    }

    private static RateLimitSurfaceStartupCheck CreateCheck(params Endpoint[] endpoints)
    {
        var serviceCollection = new ServiceCollection();
        var dataSource = new DefaultEndpointDataSource(endpoints);
        serviceCollection.AddSingleton<EndpointDataSource>(dataSource);
        var serviceProvider = serviceCollection.BuildServiceProvider();
        var catalog = CreateCatalog();
        return new RateLimitSurfaceStartupCheck(serviceProvider, catalog);
    }

    #endregion

    #region FindFailures Tests

    [Fact]
    public void FindFailures_WhenAnEndpointNamesAnUnregisteredSurface_NamesTheEndpointAndTheSurface()
    {
        var metadata = RateLimitingMetadata.ForSurface(UnregisteredSurfaceName);
        var endpoint = CreateEndpoint("unlimited endpoint", metadata);
        var catalog = CreateCatalog();

        var failures = RateLimitSurfaceStartupCheck.FindFailures([endpoint], catalog);

        var failure = Assert.Single(failures);
        Assert.Contains("'unlimited endpoint'", failure, StringComparison.Ordinal);
        Assert.Contains($"'{UnregisteredSurfaceName}'", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void FindFailures_WhenEachEndpointNamesARegisteredSurfaceOptsOutOrNamesNeither_ReturnsNone()
    {
        var registered = RateLimitingMetadata.ForSurface(RegisteredSurfaceName);
        var unregistered = RateLimitingMetadata.ForSurface(UnregisteredSurfaceName);
        Endpoint[] endpoints =
        [
            CreateEndpoint("limited", registered),
            CreateEndpoint("opted out", unregistered, RateLimitingMetadata.Disabled),
            CreateEndpoint("neither"),
        ];
        var catalog = CreateCatalog();

        var failures = RateLimitSurfaceStartupCheck.FindFailures(endpoints, catalog);

        Assert.Empty(failures);
    }

    [Fact]
    public async Task FindFailures_WhenARootGroupIsNamedForNoRegisteredSurface_ReturnsAFailureForItsEndpoint()
    {
        var builder = WebApplication.CreateSlimBuilder();
        var serviceCollection = builder.Services;
        serviceCollection.AddRateLimitingServices();
        serviceCollection.AddEndpointGroupRouting();
        var group = new TestEndpointGroup(UnregisteredSurfaceName);
        serviceCollection.AddSingleton<IEndpointGroup>(group);
        serviceCollection.AddKeyedSingleton<IEndpointProvider>(
            group.Name,
            new TestEndpointProvider()
        );
        await using var application = builder.Build();
        application.MapEndpointGroups();
        var endpoints = ((IEndpointRouteBuilder)application).DataSources.SelectMany(dataSource =>
            dataSource.Endpoints
        );
        var catalog = application.Services.GetRequiredService<IRateLimitSurfaceCatalog>();

        var failures = RateLimitSurfaceStartupCheck.FindFailures(endpoints, catalog);

        var failure = Assert.Single(failures);
        Assert.Contains($"'{UnregisteredSurfaceName}'", failure, StringComparison.Ordinal);
    }

    #endregion

    #region StartedAsync Tests

    [Fact]
    public async Task StartedAsync_WhenAnEndpointNamesAnUnregisteredSurface_Throws()
    {
        var metadata = RateLimitingMetadata.ForSurface(UnregisteredSurfaceName);
        var endpoint = CreateEndpoint("unlimited endpoint", metadata);
        var check = CreateCheck(endpoint);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            check.StartedAsync(CancellationToken.None)
        );

        Assert.Contains(
            $"'{UnregisteredSurfaceName}'",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task StartedAsync_WhenEveryNamedSurfaceIsRegistered_Completes()
    {
        var metadata = RateLimitingMetadata.ForSurface(RegisteredSurfaceName);
        var endpoint = CreateEndpoint("limited", metadata);
        var check = CreateCheck(endpoint);

        await check.StartedAsync(CancellationToken.None);
    }

    [Fact]
    public async Task StartedAsync_WithoutEndpointRouting_Completes()
    {
        await using var serviceProvider = new ServiceCollection().BuildServiceProvider();
        var catalog = CreateCatalog();
        var check = new RateLimitSurfaceStartupCheck(serviceProvider, catalog);

        await check.StartedAsync(CancellationToken.None);
    }

    #endregion
}
