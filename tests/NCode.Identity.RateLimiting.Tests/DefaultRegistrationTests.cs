// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.RateLimiting.Options;
using NCode.Identity.Registration.AspNetCore;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class DefaultRegistrationTests : BaseTests
{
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
    public async Task AddRateLimitingServices_WhenTheCoordinationHostIsConfigured_ResolvesTheGateAndTheHostScope()
    {
        var counterService = CreateStrictMock<ICounterService>().Object;
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton(counterService);
        serviceCollection.Configure<CoordinationHostOptions>(options => options.Cluster = "test");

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

    #endregion
}
