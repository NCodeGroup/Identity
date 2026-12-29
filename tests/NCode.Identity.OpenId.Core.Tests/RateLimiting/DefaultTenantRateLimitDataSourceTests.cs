// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.OpenId.Authentication.Usage;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.RateLimiting;

public sealed class DefaultTenantRateLimitDataSourceTests : BaseTests
{
    private static void AssertTenantRateLimit(
        TenantRateLimit actual,
        SettingKey<int> limitKey,
        SettingKey<int>? overageKey,
        string? usageMeter,
        string? overageUsageMeter
    )
    {
        Assert.Equal(limitKey, actual.LimitKey);
        Assert.Equal(overageKey, actual.OverageKey);
        Assert.Equal(usageMeter, actual.UsageMeter);
        Assert.Equal(overageUsageMeter, actual.OverageUsageMeter);
    }

    #region Collection Property Tests

    [Fact]
    public void Collection_SetsTheBuiltInLimitsFromTheTenantSettings()
    {
        var dataSource = new DefaultTenantRateLimitDataSource();

        var tenantRateLimits = dataSource.Collection.ToList();

        Assert.Equal(
            [
                RateLimitPartitions.Address,
                RateLimitPartitions.Tenant,
                RateLimitPartitions.DailyRequests,
                RateLimitPartitions.Client,
                RateLimitPartitions.DailyTokenRequests,
            ],
            tenantRateLimits.Select(tenantRateLimit => tenantRateLimit.Name)
        );
        AssertTenantRateLimit(
            tenantRateLimits[0],
            limitKey: OpenIdSettingKeys.RateLimitAddressPerMinute,
            overageKey: null,
            usageMeter: null,
            overageUsageMeter: null
        );
        AssertTenantRateLimit(
            tenantRateLimits[1],
            limitKey: OpenIdSettingKeys.RateLimitTenantPerMinute,
            overageKey: null,
            usageMeter: null,
            overageUsageMeter: null
        );
        AssertTenantRateLimit(
            tenantRateLimits[2],
            limitKey: OpenIdSettingKeys.QuotaTenantRequestsPerDay,
            overageKey: OpenIdSettingKeys.QuotaTenantRequestsOveragePerDay,
            usageMeter: TenantUsageMeters.Requests,
            overageUsageMeter: TenantUsageMeters.RequestsOverage
        );
        AssertTenantRateLimit(
            tenantRateLimits[3],
            limitKey: OpenIdSettingKeys.RateLimitClientPerMinute,
            overageKey: null,
            usageMeter: null,
            overageUsageMeter: null
        );
        AssertTenantRateLimit(
            tenantRateLimits[4],
            limitKey: OpenIdSettingKeys.QuotaTenantTokenRequestsPerDay,
            overageKey: OpenIdSettingKeys.QuotaTenantTokenRequestsOveragePerDay,
            usageMeter: TenantUsageMeters.TokenRequests,
            overageUsageMeter: TenantUsageMeters.TokenRequestsOverage
        );
    }

    #endregion
}
