// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.RateLimiting.Options;
using NCode.Identity.Registration.AspNetCore;
using NCode.LiveCollections;
using NCode.LiveCollections.DataSources;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class DefaultRegistrationTests : BaseTests
{
    #region Scaffolding

    private static TestRateLimitSurface CreateSurface(string name)
    {
        var keyspace = new Keyspace("test", "rate-limits");
        var scope = new TestRateLimitScope(keyspace, limit: 1);
        return new TestRateLimitSurface(name, scope);
    }

    #endregion

    #region AddRateLimitingServices Tests

    [Fact]
    public void AddRateLimitingServices_Always_RegistersTheLimiterAndTheCatalogAsSingletons()
    {
        var serviceCollection = new ServiceCollection();

        var builder = serviceCollection.AddRateLimitingServices();

        Assert.Same(serviceCollection, builder.ServiceCollection);
        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IRequestRateLimiter)
                && descriptor.ImplementationType == typeof(DefaultRequestRateLimiter)
                && descriptor.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IRateLimitDescriptorCatalog)
                && descriptor.ImplementationType == typeof(DefaultRateLimitDescriptorCatalog)
                && descriptor.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IRateLimitSurfaceCatalog)
                && descriptor.ImplementationType == typeof(DefaultRateLimitSurfaceCatalog)
                && descriptor.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IRootEndpointGroupConvention)
                && descriptor.ImplementationType == typeof(RateLimitRootEndpointGroupConvention)
                && descriptor.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationType == typeof(RateLimitSurfaceStartupCheck)
                && descriptor.Lifetime == ServiceLifetime.Singleton
        );
    }

    [Fact]
    public void AddRateLimitingServices_Always_RegistersTheGateAndTheHostScopeAsSingletons()
    {
        var serviceCollection = new ServiceCollection();

        serviceCollection.AddRateLimitingServices();

        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IRateLimitGate)
                && descriptor.ImplementationType == typeof(DefaultRateLimitGate)
                && descriptor.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IHostRateLimitScopeProvider)
                && descriptor.ImplementationType == typeof(DefaultHostRateLimitScopeProvider)
                && descriptor.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IValidateOptions<RateLimitingOptions>)
                && descriptor.ImplementationType == typeof(RateLimitingOptionsValidator)
        );
    }

    [Fact]
    public async Task AddRateLimitingServices_WhenALimitNamesNoRegisteredDescriptor_RefusesTheOptions()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.Configure<RateLimitingOptions>(options =>
            options.Limits["misspelled"] = 10
        );

        serviceCollection.AddRateLimitingServices();

        await using var serviceProvider = serviceCollection.BuildServiceProvider();
        var options = serviceProvider.GetRequiredService<IOptions<RateLimitingOptions>>();
        var exception = Assert.Throws<OptionsValidationException>(() => options.Value);
        Assert.Contains(
            "'RateLimiting:Limits:misspelled'",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AddRateLimitingServices_WhenALimitNamesNoRegisteredDescriptor_StopsTheHostFromStarting()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddRateLimitingServices();
        builder.Services.Configure<RateLimitingOptions>(x => x.Limits["misspelled"] = 10);

        using var host = builder.Build();

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            host.StartAsync(CancellationToken.None)
        );
        Assert.Contains(
            "'RateLimiting:Limits:misspelled'",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AddRateLimitingServices_WhenAHostRateLimitSurfaceNamesNoRegisteredSurface_StopsTheHostFromStarting()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddRateLimitingServices();
        builder.Services.AddSingleton(new HostRateLimitSurface { Name = "misspelled" });

        using var host = builder.Build();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(CancellationToken.None)
        );
        Assert.Contains("'misspelled'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddRateLimitingServices_WhenALimitNamesARateLimitOfNoHostSurface_StopsTheHostFromStarting()
    {
        var descriptor = new RateLimitDescriptor
        {
            Name = "address",
            Surfaces = ["tenant"],
            Stage = RateLimitStages.Request,
            Window = TimeSpan.FromMinutes(1),
            PartitionValueSelector = static _ => string.Empty,
        };
        var surface = CreateSurface("surface");
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddRateLimitingServices();
        builder.Services.AddSingleton<ICollectionDataSource<RateLimitDescriptor>>(
            new StaticCollectionDataSource<RateLimitDescriptor>([descriptor])
        );
        builder.Services.AddSingleton<IRateLimitSurface>(surface);
        builder.Services.AddSingleton(new HostRateLimitSurface { Name = "surface" });
        builder.Services.Configure<RateLimitingOptions>(x => x.Limits["address"] = 10);

        using var host = builder.Build();

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            host.StartAsync(CancellationToken.None)
        );
        Assert.Contains(
            "'RateLimiting:Limits:address'",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "the host scope judges the surfaces surface",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AddRateLimitingServices_WhenEachLimitNamesARegisteredDescriptor_LetsTheHostStart()
    {
        var descriptor = new RateLimitDescriptor
        {
            Name = "limit",
            Surfaces = ["surface"],
            Stage = RateLimitStages.Request,
            Window = TimeSpan.FromMinutes(1),
            PartitionValueSelector = static _ => string.Empty,
        };
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddRateLimitingServices();
        builder.Services.AddSingleton<ICollectionDataSource<RateLimitDescriptor>>(
            new StaticCollectionDataSource<RateLimitDescriptor>([descriptor])
        );
        var surface = CreateSurface("surface");
        builder.Services.AddSingleton<IRateLimitSurface>(surface);
        builder.Services.AddSingleton(new HostRateLimitSurface { Name = "surface" });
        builder.Services.Configure<RateLimitingOptions>(x => x.Limits["limit"] = 10);

        using var host = builder.Build();

        await host.StartAsync(CancellationToken.None);
        await host.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AddRateLimitingServices_WhenTheCoordinationHostIsConfigured_ResolvesTheGateAndTheHostScope()
    {
        var counterService = CreateStrictMock<ICounterService>().Object;
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton(counterService);
        serviceCollection.Configure<CoordinationHostOptions>(options => options.Cluster = "test");
        var surface = CreateSurface("surface");
        serviceCollection.AddSingleton<IRateLimitSurface>(surface);
        serviceCollection.AddSingleton(new HostRateLimitSurface { Name = "surface" });

        serviceCollection.AddRateLimitingServices();

        var options = new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true };
        await using var serviceProvider = serviceCollection.BuildServiceProvider(options);
        var gate = serviceProvider.GetRequiredService<IRateLimitGate>();
        var scopeProvider = serviceProvider.GetRequiredService<IHostRateLimitScopeProvider>();
        Assert.IsType<DefaultRateLimitGate>(gate);
        Assert.IsType<HostRateLimitScope>(scopeProvider.GetScope("surface"));
    }

    [Fact]
    public async Task AddRateLimitingServices_WhenTheCounterServiceIsRegistered_ResolvesTheLimiter()
    {
        var counterService = CreateStrictMock<ICounterService>().Object;
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton(counterService);

        serviceCollection.AddRateLimitingServices();

        var options = new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true };
        await using var serviceProvider = serviceCollection.BuildServiceProvider(options);
        var rateLimiter = serviceProvider.GetRequiredService<IRequestRateLimiter>();
        Assert.IsType<DefaultRequestRateLimiter>(rateLimiter);
    }

    [Fact]
    public void AddRateLimitingServices_WithANullConfiguration_Throws()
    {
        var serviceCollection = new ServiceCollection();

        var exception = Assert.Throws<ArgumentNullException>(() =>
            serviceCollection.AddRateLimitingServices(null!)
        );

        Assert.Equal("configuration", exception.ParamName);
    }

    [Fact]
    public async Task AddRateLimitingServices_WithTheRateLimitingSection_BindsItsLimits()
    {
        var descriptor = new RateLimitDescriptor
        {
            Name = "limit",
            Surfaces = ["surface"],
            Stage = RateLimitStages.Request,
            Window = TimeSpan.FromMinutes(1),
            PartitionValueSelector = static _ => string.Empty,
        };
        var settings = new Dictionary<string, string?> { ["RateLimiting:Limits:limit"] = "10" };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<ICollectionDataSource<RateLimitDescriptor>>(
            new StaticCollectionDataSource<RateLimitDescriptor>([descriptor])
        );
        serviceCollection.AddSingleton(new HostRateLimitSurface { Name = "surface" });

        serviceCollection.AddRateLimitingServices(configuration);

        await using var serviceProvider = serviceCollection.BuildServiceProvider();
        var options = serviceProvider.GetRequiredService<IOptions<RateLimitingOptions>>();
        Assert.Equal(10, options.Value.Limits["limit"]);
    }

    [Fact]
    public async Task AddRateLimitingServices_WhenTheRateLimitingSectionHasAnUnknownKey_Throws()
    {
        var settings = new Dictionary<string, string?> { ["RateLimiting:Unknown"] = "10" };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();

        serviceCollection.AddRateLimitingServices(configuration);

        await using var serviceProvider = serviceCollection.BuildServiceProvider();
        var options = serviceProvider.GetRequiredService<IOptions<RateLimitingOptions>>();
        var exception = Assert.Throws<InvalidOperationException>(() => options.Value);
        Assert.Contains("'RateLimiting:Unknown'", exception.Message, StringComparison.Ordinal);
    }

    #endregion
}
