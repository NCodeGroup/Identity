// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NCode.Identity.OpenId.GlobalDirectory;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.RateLimiting;
using NCode.Registration;

namespace NCode.Identity.OpenId.Management.ControlPlane;

public sealed class ControlPlaneAdapterRegistrationTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    public void Dispose() => MockRepository.Verify();

    private Mock<IManagementTokenValidator> MockRemoteValidator { get; }

    private Mock<IControlPlaneAuthority> MockRemoteAuthority { get; }

    public ControlPlaneAdapterRegistrationTests()
    {
        MockRemoteValidator = MockRepository.Create<IManagementTokenValidator>();
        MockRemoteAuthority = MockRepository.Create<IControlPlaneAuthority>();
    }

    private IPlatformTopology CreateTopology(bool hasDirectory)
    {
        var mockTopology = MockRepository.Create<IPlatformTopology>();
        mockTopology.SetupGet(x => x.HasDirectory).Returns(hasDirectory);
        return mockTopology.Object;
    }

    private ServiceProvider BuildServiceProvider(bool isControlPlane, bool registerRemote)
    {
        var serviceCollection = new ServiceCollection();
        var rateLimitingBuilder = serviceCollection.NewBuilder<RateLimitingLibrary>();
        serviceCollection
            .NewBuilder<OpenIdCoreLibrary>()
            .AddOpenIdManagementLibrary(rateLimitingBuilder);

        serviceCollection.AddSingleton(
            Options.Create(new CellOptions { IsControlPlane = isControlPlane })
        );
        serviceCollection.AddSingleton(MockRepository.Create<IClientPrincipalResolver>().Object);
        serviceCollection.AddSingleton(MockRepository.Create<IStoreManagerFactory>().Object);
        serviceCollection.AddSingleton(CreateTopology(registerRemote));
        serviceCollection.AddSingleton(MockRepository.Create<IAmbientTenantAccessor>().Object);
        serviceCollection.AddSingleton(MockRepository.Create<ITenantResolver>().Object);

        if (registerRemote)
        {
            serviceCollection.AddKeyedSingleton(
                ControlPlaneServiceKeys.Remote,
                MockRemoteValidator.Object
            );
            serviceCollection.AddKeyedSingleton(
                ControlPlaneServiceKeys.Remote,
                MockRemoteAuthority.Object
            );
        }

        return serviceCollection.BuildServiceProvider();
    }

    #region Resolve Tests

    [Fact]
    public async Task Resolve_ControlPlaneCellWithKeyedRemote_ReturnsLocalAdapters()
    {
        await using var serviceProvider = BuildServiceProvider(
            isControlPlane: true,
            registerRemote: true
        );

        Assert.IsType<LocalManagementTokenValidator>(
            serviceProvider.GetRequiredService<IManagementTokenValidator>()
        );
        Assert.IsType<LocalControlPlaneAuthority>(
            serviceProvider.GetRequiredService<IControlPlaneAuthority>()
        );
        var directory = serviceProvider.GetRequiredService<IControlPlanePrincipalDirectory>();
        Assert.IsType<LocalControlPlanePrincipalDirectory>(directory);
    }

    [Fact]
    public async Task Resolve_WorkloadCellWithKeyedRemote_ReturnsRemoteAdapters()
    {
        await using var serviceProvider = BuildServiceProvider(
            isControlPlane: false,
            registerRemote: true
        );

        Assert.Same(
            MockRemoteValidator.Object,
            serviceProvider.GetRequiredService<IManagementTokenValidator>()
        );
        Assert.Same(
            MockRemoteAuthority.Object,
            serviceProvider.GetRequiredService<IControlPlaneAuthority>()
        );
        var directory = serviceProvider.GetRequiredService<IControlPlanePrincipalDirectory>();
        Assert.IsType<CellPrincipalDirectory>(directory);
    }

    [Fact]
    public async Task Resolve_WorkloadCellWithoutRemote_ReturnsLocalAdapters()
    {
        await using var serviceProvider = BuildServiceProvider(
            isControlPlane: false,
            registerRemote: false
        );

        Assert.IsType<LocalManagementTokenValidator>(
            serviceProvider.GetRequiredService<IManagementTokenValidator>()
        );
        Assert.IsType<LocalControlPlaneAuthority>(
            serviceProvider.GetRequiredService<IControlPlaneAuthority>()
        );
        var directory = serviceProvider.GetRequiredService<IControlPlanePrincipalDirectory>();
        Assert.IsType<LocalControlPlanePrincipalDirectory>(directory);
    }

    #endregion
}
