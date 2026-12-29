// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Primitives;
using Moq;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.OpenId.Persistence;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.RateLimiting;
using NCode.Identity.Settings;
using NCode.LiveCollections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.RateLimiting;

public sealed class DefaultTenantRateLimitCatalogTests : BaseTests
{
    private Mock<ISettingDescriptorCollection> MockSettingDescriptors { get; }

    public DefaultTenantRateLimitCatalogTests()
    {
        MockSettingDescriptors = CreateStrictMock<ISettingDescriptorCollection>();
    }

    #region Scaffolding

    private DefaultTenantRateLimitCatalog CreateCatalog(
        IEnumerable<RateLimitDescriptor> descriptors,
        params IEnumerable<TenantRateLimit>[] dataSources
    )
    {
        var mockProvider = CreateStrictMock<ISettingDescriptorCollectionProvider>();
        mockProvider.Setup(x => x.Collection).Returns(MockSettingDescriptors.Object).Verifiable();

        return new DefaultTenantRateLimitCatalog(
            [.. dataSources.Select(items => new StaticDataSource<TenantRateLimit>(items))],
            [new StaticDataSource<RateLimitDescriptor>(descriptors)],
            mockProvider.Object
        );
    }

    private void RegisterSetting(SettingKey<int> key, bool isRegistered = true)
    {
        SettingDescriptor<int>? descriptor = isRegistered
            ? new SettingDescriptor<int>
            {
                Name = key.SettingName,
                AppliesTo = [OpenIdSettingScopes.Tenant],
            }
            : null;

        MockSettingDescriptors
            .Setup(x => x.TryGet(key, out descriptor))
            .Returns(isRegistered)
            .Verifiable();
    }

    private static SettingKey<int> GetLimitKey(string name) => new($"{name}_limit");

    private static SettingKey<int> GetOverageKey(string name) => new($"{name}_overage");

    private static RateLimitDescriptor CreateDescriptor(string name, bool isSliding = false) =>
        new()
        {
            Name = name,
            Surfaces = [OpenIdRateLimitSurfaces.OpenId],
            Stage = RateLimitStages.Request,
            Window = TimeSpan.FromMinutes(1),
            IsSliding = isSliding,
            PartitionValueSelector = static _ => string.Empty,
        };

    private static TenantRateLimit CreateTenantRateLimit(
        string name,
        SettingKey<int>? overageKey = null,
        string? usageMeter = null,
        string? overageUsageMeter = null
    ) =>
        new()
        {
            Name = name,
            LimitKey = GetLimitKey(name),
            OverageKey = overageKey,
            UsageMeter = usageMeter,
            OverageUsageMeter = overageUsageMeter,
        };

    #endregion

    #region TryGet Tests

    [Fact]
    public void TryGet_WhenTheNameIsRegistered_ReturnsTheTenantLimit()
    {
        var tenantRateLimit = CreateTenantRateLimit("limited");
        RegisterSetting(tenantRateLimit.LimitKey);
        var descriptor = CreateDescriptor("limited");
        var catalog = CreateCatalog([descriptor], [tenantRateLimit]);

        var found = catalog.TryGet("limited", out var actual);

        Assert.True(found);
        Assert.Same(tenantRateLimit, actual);
    }

    [Fact]
    public void TryGet_WhenTheNameIsUnknown_ReturnsFalse()
    {
        var tenantRateLimit = CreateTenantRateLimit("limited");
        RegisterSetting(tenantRateLimit.LimitKey);
        var descriptor = CreateDescriptor("limited");
        var catalog = CreateCatalog([descriptor], [tenantRateLimit]);

        var found = catalog.TryGet("other", out var actual);

        Assert.False(found);
        Assert.Null(actual);
    }

    #endregion

    #region Constructor Tests

    [Fact]
    public void Constructor_WhenTheTenantLimitNamesNoDescriptor_Throws()
    {
        var tenantRateLimit = CreateTenantRateLimit("orphan");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CreateCatalog([], [tenantRateLimit])
        );

        Assert.Contains("'orphan'", exception.Message);
    }

    [Fact]
    public void Constructor_WhenTwoDescriptorsShareAName_Throws()
    {
        var first = CreateDescriptor("shared");
        var second = CreateDescriptor("shared");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CreateCatalog([first, second])
        );

        Assert.Contains("'shared'", exception.Message);
    }

    [Fact]
    public void Constructor_WhenADescriptorIsNull_Throws()
    {
        RateLimitDescriptor[] descriptors = [null!];

        var exception = Assert.Throws<InvalidOperationException>(() => CreateCatalog(descriptors));

        Assert.Contains("null descriptor", exception.Message);
    }

    [Fact]
    public void Constructor_WhenATenantLimitIsNull_Throws()
    {
        TenantRateLimit[] tenantRateLimits = [null!];

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CreateCatalog([], tenantRateLimits)
        );

        Assert.Contains("null tenant limit", exception.Message);
    }

    [Fact]
    public void Constructor_WhenTwoTenantLimitsShareAName_Throws()
    {
        var first = CreateTenantRateLimit("shared");
        var second = CreateTenantRateLimit("shared");
        RegisterSetting(first.LimitKey);
        var descriptor = CreateDescriptor("shared");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CreateCatalog([descriptor], [first], [second])
        );

        Assert.Contains("'shared'", exception.Message);
    }

    [Fact]
    public void Constructor_WhenTheLimitSettingIsNotRegistered_Throws()
    {
        var tenantRateLimit = CreateTenantRateLimit("unregistered");
        RegisterSetting(tenantRateLimit.LimitKey, isRegistered: false);
        var descriptor = CreateDescriptor("unregistered");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CreateCatalog([descriptor], [tenantRateLimit])
        );

        Assert.Contains("'unregistered'", exception.Message);
    }

    [Fact]
    public void Constructor_WhenASlidingWindowHasAnOverage_Throws()
    {
        var overageKey = GetOverageKey("sliding");
        var tenantRateLimit = CreateTenantRateLimit("sliding", overageKey: overageKey);
        RegisterSetting(tenantRateLimit.LimitKey);
        RegisterSetting(overageKey);
        var descriptor = CreateDescriptor("sliding", isSliding: true);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CreateCatalog([descriptor], [tenantRateLimit])
        );

        Assert.Contains("'sliding'", exception.Message);
    }

    [Fact]
    public void Constructor_WhenAnOverageMeterHasNoOverageSetting_Throws()
    {
        var tenantRateLimit = CreateTenantRateLimit("meter", overageUsageMeter: "meter_overage");
        RegisterSetting(tenantRateLimit.LimitKey);
        var descriptor = CreateDescriptor("meter");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CreateCatalog([descriptor], [tenantRateLimit])
        );

        Assert.Contains("'meter'", exception.Message);
    }

    [Fact]
    public void Constructor_WhenAUsageMeterIsTooLong_Throws()
    {
        var meter = new string('m', OpenIdMaxLengths.UsageMeter + 1);
        var tenantRateLimit = CreateTenantRateLimit("long", usageMeter: meter);
        RegisterSetting(tenantRateLimit.LimitKey);
        var descriptor = CreateDescriptor("long");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CreateCatalog([descriptor], [tenantRateLimit])
        );

        Assert.Contains("'long'", exception.Message);
    }

    #endregion

    private sealed class StaticDataSource<T>(IEnumerable<T> items) : ICollectionDataSource<T>
    {
        public IEnumerable<T> Collection { get; } = [.. items];

        public IChangeToken GetChangeToken() => NullChangeToken.Singleton;
    }
}
