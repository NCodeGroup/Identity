// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using NCode.Identity.OpenId.Persistence;
using NCode.Identity.RateLimiting;
using NCode.Identity.Settings;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Provides the default implementation of <see cref="ITenantRateLimitCatalog"/> over the registered
/// <see cref="TenantRateLimit"/> data sources.
/// </summary>
/// <remarks>
/// <para>
/// The tenant limits are static, so the constructor reads each data source once and does not watch its change token.
/// </para>
/// <para>
/// The constructor throws an <see cref="InvalidOperationException"/> when a data source contributes a null tenant limit
/// or rate-limit descriptor, or two rate-limit descriptors share a name, and one that names the tenant limit when the
/// registered tenant limits are inconsistent: a name names no registered rate-limit descriptor, two tenant limits share
/// a name, a limit or overage key does not name a registered <c>int</c> setting, a sliding window has an overage, an
/// overage meter has no overage setting, or a usage meter is empty or longer than
/// <see cref="OpenIdMaxLengths.UsageMeter"/> characters.
/// </para>
/// </remarks>
// See ADR-1246.
internal sealed class DefaultTenantRateLimitCatalog : ITenantRateLimitCatalog
{
    private FrozenDictionary<string, TenantRateLimit> TenantRateLimits { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultTenantRateLimitCatalog"/> class.
    /// </summary>
    /// <param name="dataSources">The data sources that contribute the tenant limits.</param>
    /// <param name="descriptorDataSources">The data sources that contribute the rate-limit descriptors.</param>
    /// <param name="settingDescriptorCollectionProvider">The provider of the registered setting descriptors.</param>
    public DefaultTenantRateLimitCatalog(
        IEnumerable<ICollectionDataSource<TenantRateLimit>> dataSources,
        IEnumerable<ICollectionDataSource<RateLimitDescriptor>> descriptorDataSources,
        ISettingDescriptorCollectionProvider settingDescriptorCollectionProvider
    )
    {
        var settingDescriptors = settingDescriptorCollectionProvider.Collection;
        var descriptors = new Dictionary<string, RateLimitDescriptor>(StringComparer.Ordinal);
        foreach (var descriptorDataSource in descriptorDataSources)
        {
            foreach (var descriptor in descriptorDataSource.Collection)
            {
                if (descriptor is null)
                    throw new InvalidOperationException(
                        "A rate-limit descriptor data source contributed a null descriptor."
                    );

                if (!descriptors.TryAdd(descriptor.Name, descriptor))
                    throw new InvalidOperationException(
                        $"More than one rate limit is named '{descriptor.Name}'."
                    );
            }
        }

        var tenantRateLimits = new Dictionary<string, TenantRateLimit>(StringComparer.Ordinal);
        foreach (var dataSource in dataSources)
        {
            foreach (var tenantRateLimit in dataSource.Collection)
            {
                if (tenantRateLimit is null)
                    throw new InvalidOperationException(
                        "A tenant limit data source contributed a null tenant limit."
                    );

                var name = tenantRateLimit.Name;
                if (!descriptors.TryGetValue(name, out var descriptor))
                    throw new InvalidOperationException(
                        $"The tenant limit '{name}' names no registered rate-limit descriptor."
                    );

                if (!tenantRateLimits.TryAdd(name, tenantRateLimit))
                    throw new InvalidOperationException(
                        $"More than one tenant limit is named '{name}'."
                    );

                Validate(tenantRateLimit, descriptor, settingDescriptors);
            }
        }

        TenantRateLimits = tenantRateLimits.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public bool TryGet(string name, [NotNullWhen(true)] out TenantRateLimit? tenantRateLimit) =>
        TenantRateLimits.TryGetValue(name, out tenantRateLimit);

    /// <summary>
    /// Checks one tenant limit against its descriptor and the registered setting descriptors.
    /// </summary>
    /// <param name="tenantRateLimit">The tenant limit to check.</param>
    /// <param name="descriptor">The rate-limit descriptor the tenant limit names.</param>
    /// <param name="settingDescriptors">The registered setting descriptors.</param>
    /// <exception cref="InvalidOperationException">The limit or overage key names no registered <c>int</c> setting, the
    /// descriptor's window is sliding and the tenant limit has an overage, the tenant limit has an overage usage meter
    /// but no overage setting, or a usage meter is empty or too long.</exception>
    private static void Validate(
        TenantRateLimit tenantRateLimit,
        RateLimitDescriptor descriptor,
        ISettingDescriptorCollection settingDescriptors
    )
    {
        var name = tenantRateLimit.Name;
        if (!settingDescriptors.TryGet(tenantRateLimit.LimitKey, out _))
            throw new InvalidOperationException(
                $"The rate limit '{name}' names the limit setting '{tenantRateLimit.LimitKey.SettingName}', which is not a registered int setting."
            );

        if (
            tenantRateLimit.OverageKey is { } overageKey
            && !settingDescriptors.TryGet(overageKey, out _)
        )
            throw new InvalidOperationException(
                $"The rate limit '{name}' names the overage setting '{overageKey.SettingName}', which is not a registered int setting."
            );

        if (descriptor.IsSliding && tenantRateLimit.OverageKey is not null)
            throw new InvalidOperationException(
                $"The rate limit '{name}' has a sliding window, so it cannot have an overage."
            );

        if (tenantRateLimit.OverageUsageMeter is not null && tenantRateLimit.OverageKey is null)
            throw new InvalidOperationException(
                $"The rate limit '{name}' has an overage usage meter but no overage setting."
            );

        ValidateUsageMeter(name, nameof(TenantRateLimit.UsageMeter), tenantRateLimit.UsageMeter);
        ValidateUsageMeter(
            name,
            nameof(TenantRateLimit.OverageUsageMeter),
            tenantRateLimit.OverageUsageMeter
        );
    }

    /// <summary>
    /// Checks the length of a usage meter of a tenant limit.
    /// </summary>
    /// <param name="name">The name of the tenant limit.</param>
    /// <param name="property">The name of the property that holds the meter.</param>
    /// <param name="meter">The usage meter, or <see langword="null"/> when the tenant limit has none.</param>
    /// <exception cref="InvalidOperationException"><paramref name="meter"/> is empty or longer than
    /// <see cref="OpenIdMaxLengths.UsageMeter"/> characters.</exception>
    private static void ValidateUsageMeter(string name, string property, string? meter)
    {
        if (meter is null)
            return;

        if (meter.Length is 0 or > OpenIdMaxLengths.UsageMeter)
            throw new InvalidOperationException(
                $"The {property} of the rate limit '{name}' must have between 1 and {OpenIdMaxLengths.UsageMeter} characters."
            );
    }
}
