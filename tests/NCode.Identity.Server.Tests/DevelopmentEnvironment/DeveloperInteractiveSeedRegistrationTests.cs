// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NCode.Identity.OpenId.Tenants;
using NCode.Registration;
using Xunit;

namespace NCode.Identity.Server.Tests;

public sealed class DeveloperInteractiveSeedRegistrationTests : BaseTests
{
    private const string ControlPlaneTenantId = "default";

    // The seed's options are bound and validated as the host starts, and the validator reads the control-plane tenant
    // only when an administrator is seeded into a named tenant.
    private IHost BuildHost(
        Dictionary<string, string?> configurationData,
        bool readsControlPlaneTenant
    )
    {
        var hostBuilder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        hostBuilder.Configuration.AddInMemoryCollection(configurationData);

        var mockTenantResolver = CreateStrictMock<ITenantResolver>();
        if (readsControlPlaneTenant)
        {
            mockTenantResolver
                .Setup(x => x.GetControlPlaneTenantId())
                .Returns(ControlPlaneTenantId)
                .Verifiable();
        }

        hostBuilder.Services.AddSingleton(mockTenantResolver.Object);

        var mockBuilder = CreateStrictMock<IServiceBuilder<IdentityServer>>();
        mockBuilder.Setup(x => x.ServiceCollection).Returns(hostBuilder.Services).Verifiable();
        mockBuilder.Object.AddDeveloperInteractiveSeed(hostBuilder.Configuration);

        return hostBuilder.Build();
    }

    #region AddDeveloperInteractiveSeed Tests

    [Fact]
    public async Task AddDeveloperInteractiveSeed_WhenNothingToSeed_StartsWithoutATenant()
    {
        using var host = BuildHost([], readsControlPlaneTenant: false);

        await host.StartAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task AddDeveloperInteractiveSeed_WhenTheAdministratorIsSeededIntoTheControlPlaneTenant_Starts()
    {
        using var host = BuildHost(
            new Dictionary<string, string?>
            {
                ["DeveloperInteractiveSeed:TenantId"] = ControlPlaneTenantId,
                ["DeveloperInteractiveSeed:AdminPassword"] = "dev-password",
            },
            readsControlPlaneTenant: true
        );

        await host.StartAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task AddDeveloperInteractiveSeed_WhenSomethingToSeedAndNoTenantIsNamed_FailsToStart()
    {
        // Seeding every tenant would hand each tenant created at runtime a well-known administrator.
        using var host = BuildHost(
            new Dictionary<string, string?>
            {
                ["DeveloperInteractiveSeed:AdminPassword"] = "dev-password",
            },
            readsControlPlaneTenant: false
        );

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            host.StartAsync()
        );

        Assert.Contains(
            "('DeveloperInteractiveSeed:TenantId') is required",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AddDeveloperInteractiveSeed_WhenTheAdministratorIsSeededIntoAnotherTenant_FailsToStart()
    {
        // The platform role is read in the control-plane tenant, so an administrator seeded elsewhere would hold none.
        using var host = BuildHost(
            new Dictionary<string, string?>
            {
                ["DeveloperInteractiveSeed:TenantId"] = "workload",
                ["DeveloperInteractiveSeed:AdminPassword"] = "dev-password",
            },
            readsControlPlaneTenant: true
        );

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            host.StartAsync()
        );

        Assert.Contains(
            $"must name the control-plane tenant '{ControlPlaneTenantId}'",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    #endregion
}
