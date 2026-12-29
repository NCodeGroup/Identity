// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Management.RateLimiting;
using NCode.Identity.RateLimiting;
using NCode.LiveCollections;
using NCode.Registration;

namespace NCode.Identity.OpenId.Management;

public sealed class DefaultRegistrationTests
{
    #region AddOpenIdManagementLibrary Tests

    [Fact]
    public void AddOpenIdManagementLibrary_Always_RegistersTheHostDataProtection()
    {
        var serviceCollection = new ServiceCollection();
        var rateLimitingBuilder = serviceCollection.NewBuilder<RateLimitingLibrary>();

        serviceCollection
            .NewBuilder<OpenIdCoreLibrary>()
            .AddOpenIdManagementLibrary(rateLimitingBuilder);

        Assert.Contains(serviceCollection, x => x.ServiceType == typeof(IDataProtectionProvider));
    }

    [Fact]
    public void AddOpenIdManagementLibrary_Always_RegistersTheApiRateLimitSurfaceAndItsLimits()
    {
        var serviceCollection = new ServiceCollection();
        var rateLimitingBuilder = serviceCollection.NewBuilder<RateLimitingLibrary>();

        serviceCollection
            .NewBuilder<OpenIdCoreLibrary>()
            .AddOpenIdManagementLibrary(rateLimitingBuilder);

        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IRateLimitSurface)
                && descriptor.ImplementationType == typeof(ManagementRateLimitSurface)
                && descriptor.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(ICollectionDataSource<RateLimitDescriptor>)
                && descriptor.ImplementationType == typeof(ManagementRateLimitDescriptorDataSource)
                && descriptor.Lifetime == ServiceLifetime.Singleton
        );
    }

    [Fact]
    public void AddOpenIdManagementLibrary_WhenTheRateLimitingBuilderIsNull_Throws()
    {
        var serviceCollection = new ServiceCollection();
        var builder = serviceCollection.NewBuilder<OpenIdCoreLibrary>();

        Assert.Throws<ArgumentNullException>(() => builder.AddOpenIdManagementLibrary(null!));
    }

    #endregion
}
