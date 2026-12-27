// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Registration;

namespace NCode.Identity.Cryptography.Tests;

public class DefaultRegistrationTests
{
    #region Helpers

    private sealed class TestServiceCollection : List<ServiceDescriptor>, IServiceCollection;

    #endregion

    #region AddCryptographyLibrary Tests

    [Fact]
    public void AddCryptographyLibrary_Always_ReturnsTheMarkerBuilder()
    {
        var serviceCollection = new TestServiceCollection();

        var builder = serviceCollection.AddCryptographyLibrary();

        Assert.IsAssignableFrom<IServiceBuilder<CryptographyLibrary>>(builder);
        Assert.Same(serviceCollection, builder.ServiceCollection);
    }

    [Fact]
    public void AddCryptographyLibrary_Always_RegistersTheLibraryServices()
    {
        var serviceCollection = new TestServiceCollection();

        serviceCollection.AddCryptographyLibrary();

        var service = Assert.Single(
            serviceCollection,
            x => x.ServiceType == typeof(ICryptoService)
        );
        Assert.Equal(ServiceLifetime.Singleton, service.Lifetime);
        Assert.Equal(typeof(DefaultCryptoService), service.ImplementationType);
    }

    [Fact]
    public void AddCryptographyLibrary_WhenCalledTwice_Throws()
    {
        var serviceCollection = new TestServiceCollection();
        serviceCollection.AddCryptographyLibrary();

        Assert.Throws<InvalidOperationException>(() => serviceCollection.AddCryptographyLibrary());

        Assert.Single(serviceCollection, x => x.ServiceType == typeof(ICryptoService));
    }

    #endregion
}
