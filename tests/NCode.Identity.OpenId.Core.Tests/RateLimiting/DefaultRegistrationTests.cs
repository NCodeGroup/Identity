// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Authentication;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.RateLimiting;
using NCode.Registration;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.RateLimiting;

public sealed class DefaultRegistrationTests
{
    #region AddRateLimitingServices Tests

    [Fact]
    public void AddRateLimitingServices_Always_RegistersTheOpenIdSurfaceAndTheTenantRateLimiter()
    {
        var serviceCollection = new ServiceCollection();
        var rateLimitingBuilder = new ServiceBuilder<RateLimitingLibrary>(serviceCollection);
        var builder = new ServiceBuilder<OpenIdAuthenticationLibrary>(serviceCollection);

        var result = builder.AddRateLimitingServices(rateLimitingBuilder);

        Assert.Same(builder, result);

        var surface = Assert.Single(
            serviceCollection,
            descriptor => descriptor.ServiceType == typeof(IRateLimitSurface)
        );
        Assert.Equal(typeof(OpenIdRateLimitSurface), surface.ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton, surface.Lifetime);

        var limiter = Assert.Single(
            serviceCollection,
            descriptor => descriptor.ServiceType == typeof(ITenantRateLimiter)
        );
        Assert.Equal(typeof(DefaultTenantRateLimiter), limiter.ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton, limiter.Lifetime);
    }

    [Fact]
    public void AddRateLimitingServices_Always_RegistersTheTenantRateLimitScopeProvider()
    {
        var serviceCollection = new ServiceCollection();
        var rateLimitingBuilder = new ServiceBuilder<RateLimitingLibrary>(serviceCollection);
        var builder = new ServiceBuilder<OpenIdAuthenticationLibrary>(serviceCollection);

        builder.AddRateLimitingServices(rateLimitingBuilder);

        var provider = Assert.Single(
            serviceCollection,
            descriptor => descriptor.ServiceType == typeof(ITenantRateLimitScopeProvider)
        );
        Assert.Equal(typeof(DefaultTenantRateLimitScopeProvider), provider.ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton, provider.Lifetime);
    }

    [Fact]
    public void AddRateLimitingServices_WithoutTheRateLimitingBuilder_Throws()
    {
        var serviceCollection = new ServiceCollection();
        var builder = new ServiceBuilder<OpenIdAuthenticationLibrary>(serviceCollection);

        Assert.Throws<ArgumentNullException>(() => builder.AddRateLimitingServices(null!));
    }

    #endregion
}
