// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.RateLimiting;
using NCode.Identity.Settings;
using NCode.LiveCollections;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Provides extension methods to configure the per-tenant rate-limiting services.
/// </summary>
internal static class DefaultRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder"/> to configure services for
    /// <see cref="OpenIdAuthenticationLibrary"/>.</param>
    extension(IServiceBuilder<OpenIdAuthenticationLibrary> builder)
    {
        /// <summary>
        /// Configures the OpenID provider's rate limits on the <c>openid</c> surface: the surface, which the rate-limit
        /// gate on the OpenID endpoint group judges in the tenant's scope, its descriptors, the tenant limits and
        /// rate-limit setting descriptors that set them, the tenant rate limiter that judges its later stages, and the
        /// <see cref="ITenantRateLimitScopeProvider"/> through which another surface that serves a tenant, such as the
        /// interactive sign-in and consent surface, counts in the same tenant scope. The judging is the request rate
        /// limiter's, which the rate-limiting library registers.
        /// </summary>
        /// <param name="rateLimitingBuilder">The <see cref="RateLimitingLibrary"/> builder, the compile-time proof that
        /// the request rate limiter the tenant rate limiter judges through is registered.</param>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<OpenIdAuthenticationLibrary> AddRateLimitingServices(
            IServiceBuilder<RateLimitingLibrary> rateLimitingBuilder
        )
        {
            ArgumentNullException.ThrowIfNull(rateLimitingBuilder);

            var serviceCollection = builder.ServiceCollection;

            serviceCollection.AddMetrics();
            serviceCollection.TryAddSingleton(TimeProvider.System);
            serviceCollection.TryAddSingleton<AuthenticationMetrics>();
            serviceCollection.TryAddSingleton<ITenantRateLimiter, DefaultTenantRateLimiter>();
            serviceCollection.TryAddSingleton<
                ITenantRateLimitScopeProvider,
                DefaultTenantRateLimitScopeProvider
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IRateLimitSurface,
                OpenIdRateLimitSurface
            >();
            serviceCollection.TryAddSingleton<
                ITenantRateLimitCatalog,
                DefaultTenantRateLimitCatalog
            >();
            serviceCollection.TryAddEnumerableSingleton<
                ICollectionDataSource<SettingDescriptor>,
                DefaultRateLimitSettingDescriptorDataSource
            >();
            serviceCollection.TryAddEnumerableSingleton<
                ICollectionDataSource<RateLimitDescriptor>,
                DefaultRateLimitDescriptorDataSource
            >();
            serviceCollection.TryAddEnumerableSingleton<
                ICollectionDataSource<TenantRateLimit>,
                DefaultTenantRateLimitDataSource
            >();

            return builder;
        }
    }
}
