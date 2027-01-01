// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Server.DevelopmentEnvironment;
using Xunit;

namespace NCode.Identity.Server.Tests;

public sealed class DeveloperInteractiveSeedOptionsValidatorTests : BaseTests
{
    private const string ControlPlaneTenantId = "default";

    // The control-plane tenant is read only when an administrator is seeded into a named tenant.
    private DeveloperInteractiveSeedOptionsValidator CreateValidator(bool readsControlPlaneTenant)
    {
        var mockTenantResolver = CreateStrictMock<ITenantResolver>();
        if (readsControlPlaneTenant)
        {
            mockTenantResolver
                .Setup(x => x.GetControlPlaneTenantId())
                .Returns(ControlPlaneTenantId)
                .Verifiable();
        }

        return new DeveloperInteractiveSeedOptionsValidator(mockTenantResolver.Object);
    }

    private static DeveloperInteractiveSeedOptions CreateOptions(
        string? tenantId,
        string? adminPassword
    ) =>
        new()
        {
            TenantId = tenantId,
            AdminPassword = adminPassword,
            SpaClients =
            [
                new DeveloperSpaClientSeed
                {
                    ClientId = "spa",
                    RedirectUris = ["https://spa.example/callback"],
                },
            ],
        };

    #region Validate Tests

    [Fact]
    public void Validate_WhenNothingToSeed_NeedsNoTenant()
    {
        var validator = CreateValidator(readsControlPlaneTenant: false);

        var result = validator.Validate(name: null, new DeveloperInteractiveSeedOptions());

        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "dev-password")]
    [InlineData("", null)]
    [InlineData("", "dev-password")]
    public void Validate_WhenSomethingToSeedAndNoTenantIsNamed_Fails(
        string? tenantId,
        string? adminPassword
    )
    {
        // Seeding every tenant would hand each tenant created at runtime a well-known administrator.
        var validator = CreateValidator(readsControlPlaneTenant: false);

        var result = validator.Validate(name: null, CreateOptions(tenantId, adminPassword));

        Assert.True(result.Failed);
        Assert.Contains(
            "DeveloperInteractiveSeedOptions.TenantId ('DeveloperInteractiveSeed:TenantId') is required",
            result.FailureMessage,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Validate_WhenOnlyClientsAreSeeded_AcceptsAnyTenant()
    {
        var validator = CreateValidator(readsControlPlaneTenant: false);

        var result = validator.Validate(name: null, CreateOptions("workload", adminPassword: null));

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenTheAdministratorIsSeededIntoTheControlPlaneTenant_Succeeds()
    {
        var validator = CreateValidator(readsControlPlaneTenant: true);

        var result = validator.Validate(
            name: null,
            CreateOptions(ControlPlaneTenantId, "dev-password")
        );

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenTheAdministratorIsSeededIntoAnotherTenant_Fails()
    {
        // The platform role is read in the control-plane tenant, so an administrator seeded elsewhere would hold none.
        var validator = CreateValidator(readsControlPlaneTenant: true);

        var result = validator.Validate(name: null, CreateOptions("workload", "dev-password"));

        Assert.True(result.Failed);
        Assert.Contains(
            "DeveloperInteractiveSeedOptions.TenantId ('DeveloperInteractiveSeed:TenantId') must name the control-plane "
                + $"tenant '{ControlPlaneTenantId}'",
            result.FailureMessage,
            StringComparison.Ordinal
        );
        Assert.EndsWith("; it is 'workload'.", result.FailureMessage, StringComparison.Ordinal);
    }

    #endregion
}
