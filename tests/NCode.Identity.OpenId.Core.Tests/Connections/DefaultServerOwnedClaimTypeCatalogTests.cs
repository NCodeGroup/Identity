// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Settings;
using NCode.LiveCollections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class DefaultServerOwnedClaimTypeCatalogTests : BaseTests
{
    private sealed class TestDataSource(params string[] names)
        : ICollectionDataSource<ServerOwnedClaimType>
    {
        public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

        public IEnumerable<ServerOwnedClaimType> Collection { get; } =
            names.Select(name => new ServerOwnedClaimType { Name = name }).ToList();
    }

    private static DefaultServerOwnedClaimTypeCatalog CreateBuiltInCatalog() =>
        new([new DefaultServerOwnedClaimTypeDataSource()]);

    // A registered claim type is the server's in every tenant, so the settings are read only for another one.
    private IReadOnlySettingCollection CreateUnreadSettings() =>
        CreateStrictMock<IReadOnlySettingCollection>().Object;

    private IReadOnlySettingCollection CreateSettings(params string[] subjectClaimTypes)
    {
        var settings = CreateStrictMock<IReadOnlySettingCollection>();
        settings
            .Setup(x => x.GetValue(OpenIdSettingKeys.SubjectClaimTypes))
            .Returns(subjectClaimTypes)
            .Verifiable();
        return settings.Object;
    }

    #region Constructor Tests

    [Fact]
    public void Constructor_WhenTwoDataSourcesNameOneClaimType_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultServerOwnedClaimTypeCatalog([
                new TestDataSource("region"),
                new TestDataSource("Region"),
            ])
        );

        Assert.Contains("'Region'", exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Constructor_WhenAClaimTypeHasNoName_Throws(string name)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultServerOwnedClaimTypeCatalog([new TestDataSource(name)])
        );

        Assert.Contains(nameof(TestDataSource), exception.Message);
    }

    #endregion

    #region ClaimTypes Property Tests

    [Fact]
    public void ClaimTypes_WithTheBuiltInDataSource_AreTheClaimTypesTheServerStates()
    {
        string[] expected =
        [
            "sub",
            "iss",
            "aud",
            "azp",
            "client_id",
            "exp",
            "nbf",
            "iat",
            "jti",
            "nonce",
            "scope",
            "cnf",
            "at_hash",
            "c_hash",
            "s_hash",
            "events",
            "typ",
            "idp",
            "urn:ncode:identity:connection",
            "tid",
            "sid",
            "auth_time",
            "amr",
            "acr",
            "act",
            "may_act",
            "urn:ncode:identity:presented",
            "email_verified",
            "phone_number_verified",
            "profile_metadata",
            "system_metadata",
        ];

        var actual = CreateBuiltInCatalog().ClaimTypes.Select(claimType => claimType.Name);

        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    #endregion

    #region IsServerOwned Tests

    [Theory]
    [InlineData("amr")]
    [InlineData("Email_Verified")]
    public void IsServerOwned_WhenTheClaimTypeIsRegistered_ReturnsTrue(string claimType)
    {
        Assert.True(CreateBuiltInCatalog().IsServerOwned(claimType, CreateUnreadSettings()));
    }

    [Fact]
    public void IsServerOwned_WhenAPackageContributesTheClaimType_ReturnsTrue()
    {
        var catalog = new DefaultServerOwnedClaimTypeCatalog([
            new DefaultServerOwnedClaimTypeDataSource(),
            new TestDataSource("region"),
        ]);

        Assert.True(catalog.IsServerOwned("region", CreateUnreadSettings()));
    }

    [Theory]
    [InlineData("employee_number")]
    [InlineData("Employee_Number")]
    public void IsServerOwned_WhenTheClaimTypeCarriesTheTenantsSubject_ReturnsTrue(string claimType)
    {
        var settings = CreateSettings("sub", "employee_number");

        Assert.True(CreateBuiltInCatalog().IsServerOwned(claimType, settings));
    }

    [Fact]
    public void IsServerOwned_WhenNobodyClaimsTheClaimType_ReturnsFalse()
    {
        var settings = CreateSettings("sub");

        Assert.False(CreateBuiltInCatalog().IsServerOwned("employee_number", settings));
    }

    #endregion

    #region CanLocalAccountHold Tests

    [Theory]
    [InlineData("amr")]
    [InlineData("Auth_Time")]
    [InlineData("email_verified")]
    public void CanLocalAccountHold_WhenTheServerStatesTheClaimType_ReturnsFalse(string claimType)
    {
        Assert.False(CreateBuiltInCatalog().CanLocalAccountHold(claimType, CreateUnreadSettings()));
    }

    [Theory]
    [InlineData("phone_number_verified")]
    [InlineData("department")]
    public void CanLocalAccountHold_WhenTheAccountRecordsTheClaimType_ReturnsTrue(string claimType)
    {
        var settings = CreateSettings("sub");

        Assert.True(CreateBuiltInCatalog().CanLocalAccountHold(claimType, settings));
    }

    [Theory]
    [InlineData("Employee_Number")]
    [InlineData("phone_number_verified")]
    public void CanLocalAccountHold_WhenTheClaimTypeCarriesTheTenantsSubject_ReturnsFalse(
        string claimType
    )
    {
        var settings = CreateSettings("sub", "employee_number", "phone_number_verified");

        Assert.False(CreateBuiltInCatalog().CanLocalAccountHold(claimType, settings));
    }

    [Fact]
    public void CanLocalAccountHold_WhenAPackageContributesTheClaimType_ReturnsFalse()
    {
        var catalog = new DefaultServerOwnedClaimTypeCatalog([
            new DefaultServerOwnedClaimTypeDataSource(),
            new TestDataSource("region"),
        ]);

        Assert.False(catalog.CanLocalAccountHold("region", CreateUnreadSettings()));
    }

    #endregion

    #region StartAsync Tests

    [Fact]
    public async Task StartAsync_WhenAClaimTypeIsRegisteredTwice_Throws()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<ICollectionDataSource<ServerOwnedClaimType>>(
            new TestDataSource("region", "region")
        );
        serviceCollection.AddSingleton<
            IServerOwnedClaimTypeCatalog,
            DefaultServerOwnedClaimTypeCatalog
        >();
        serviceCollection.AddSingleton<IHostedService, DefaultServerOwnedClaimTypeCatalogWarmup>();
        await using var provider = serviceCollection.BuildServiceProvider();

        var warmup = provider.GetRequiredService<IHostedService>();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            warmup.StartAsync(CancellationToken.None)
        );
    }

    [Fact]
    public async Task StartAsync_WithTheBuiltInDataSource_Completes()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<
            ICollectionDataSource<ServerOwnedClaimType>,
            DefaultServerOwnedClaimTypeDataSource
        >();
        serviceCollection.AddSingleton<
            IServerOwnedClaimTypeCatalog,
            DefaultServerOwnedClaimTypeCatalog
        >();
        serviceCollection.AddSingleton<IHostedService, DefaultServerOwnedClaimTypeCatalogWarmup>();
        await using var provider = serviceCollection.BuildServiceProvider();

        var warmup = provider.GetRequiredService<IHostedService>();
        await warmup.StartAsync(CancellationToken.None);
        await warmup.StopAsync(CancellationToken.None);
    }

    #endregion
}
