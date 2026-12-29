// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Primitives;
using NCode.Identity.OpenId.Authentication.Usage;
using NCode.Identity.OpenId.Settings;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Provides an additive <see cref="TenantRateLimit"/> data source for the OpenID Provider's own rate limits and daily
/// quotas: each reads its limit and overage from the settings that the rate-limit setting descriptors register, and the
/// daily quotas meter the tenant's usage.
/// </summary>
// See ADR-1246, ADR-1198 and ADR-1199.
internal sealed class DefaultTenantRateLimitDataSource : ICollectionDataSource<TenantRateLimit>
{
    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<TenantRateLimit> Collection
    {
        get
        {
            yield return new TenantRateLimit
            {
                Name = RateLimitPartitions.Address,
                LimitKey = OpenIdSettingKeys.RateLimitAddressPerMinute,
            };

            yield return new TenantRateLimit
            {
                Name = RateLimitPartitions.Tenant,
                LimitKey = OpenIdSettingKeys.RateLimitTenantPerMinute,
            };

            yield return new TenantRateLimit
            {
                Name = RateLimitPartitions.DailyRequests,
                LimitKey = OpenIdSettingKeys.QuotaTenantRequestsPerDay,
                OverageKey = OpenIdSettingKeys.QuotaTenantRequestsOveragePerDay,
                UsageMeter = TenantUsageMeters.Requests,
                OverageUsageMeter = TenantUsageMeters.RequestsOverage,
            };

            yield return new TenantRateLimit
            {
                Name = RateLimitPartitions.Client,
                LimitKey = OpenIdSettingKeys.RateLimitClientPerMinute,
            };

            yield return new TenantRateLimit
            {
                Name = RateLimitPartitions.DailyTokenRequests,
                LimitKey = OpenIdSettingKeys.QuotaTenantTokenRequestsPerDay,
                OverageKey = OpenIdSettingKeys.QuotaTenantTokenRequestsOveragePerDay,
                UsageMeter = TenantUsageMeters.TokenRequests,
                OverageUsageMeter = TenantUsageMeters.TokenRequestsOverage,
            };
        }
    }
}
