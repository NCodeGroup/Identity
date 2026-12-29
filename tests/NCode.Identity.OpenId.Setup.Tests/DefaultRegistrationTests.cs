// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NCode.Identity.OpenId.Management;
using NCode.Identity.OpenId.Setup.RateLimiting;
using NCode.Identity.RateLimiting;
using NCode.LiveCollections;
using NCode.Registration;

namespace NCode.Identity.OpenId.Setup;

public sealed class DefaultRegistrationTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    public void Dispose() => MockRepository.Verify();

    #region AddInstanceSetup Tests

    [Fact]
    public void AddInstanceSetup_Always_RegistersTheSetupRateLimitSurfaceAndItsLimit()
    {
        var configuration = new ConfigurationBuilder().Build();
        var mockHostEnvironment = MockRepository.Create<IHostEnvironment>();
        var serviceCollection = new ServiceCollection();

        serviceCollection
            .NewBuilder<OpenIdManagementLibrary>()
            .AddInstanceSetup(configuration, mockHostEnvironment.Object);

        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IRateLimitSurface)
                && descriptor.ImplementationType == typeof(SetupRateLimitSurface)
                && descriptor.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(ICollectionDataSource<RateLimitDescriptor>)
                && descriptor.ImplementationType == typeof(SetupRateLimitDescriptorDataSource)
                && descriptor.Lifetime == ServiceLifetime.Singleton
        );
    }

    [Fact]
    public void AddInstanceSetup_WhenCalledTwice_RegistersTheSetupRateLimitSurfaceOnce()
    {
        var configuration = new ConfigurationBuilder().Build();
        var mockHostEnvironment = MockRepository.Create<IHostEnvironment>();
        var serviceCollection = new ServiceCollection();
        var builder = serviceCollection.NewBuilder<OpenIdManagementLibrary>();

        builder.AddInstanceSetup(configuration, mockHostEnvironment.Object);
        builder.AddInstanceSetup(configuration, mockHostEnvironment.Object);

        Assert.Single(
            serviceCollection,
            descriptor => descriptor.ImplementationType == typeof(SetupRateLimitSurface)
        );
        Assert.Single(
            serviceCollection,
            descriptor =>
                descriptor.ImplementationType == typeof(SetupRateLimitDescriptorDataSource)
        );
    }

    #endregion
}
