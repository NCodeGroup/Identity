// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NCode.Coordination;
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
