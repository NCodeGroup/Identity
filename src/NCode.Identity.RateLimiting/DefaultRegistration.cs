// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.Registration.AspNetCore;
using NCode.Registration;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides extension methods for <see cref="IServiceCollection"/> to register the rate-limiting library.
/// </summary>
// See ADR-1246.
[PublicAPI]
public static class DefaultRegistration
{
    /// <param name="serviceCollection">The <see cref="IServiceCollection"/> to add services to.</param>
    extension(IServiceCollection serviceCollection)
    {
        /// <summary>
        /// Registers the rate-limiting library: the request rate limiter, the catalogs of the registered rate-limit
        /// descriptors and surfaces, the rate-limit gate, and the convention that limits every root endpoint group
        /// <c>MapEndpointGroups()</c> maps by the surface its name names. The limiter counts through the
        /// <see cref="NCode.Coordination.ICounterService"/> the composition root registers, so the limits hold across
        /// every node that shares its coordination store.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> for the rate-limiting library so that calls can be
        /// chained.</returns>
        [PublicAPI]
        public IServiceBuilder<RateLimitingLibrary> AddRateLimitingServices()
        {
            ArgumentNullException.ThrowIfNull(serviceCollection);

            serviceCollection.TryAddSingleton(TimeProvider.System);
            serviceCollection.TryAddSingleton<IRequestRateLimiter, DefaultRequestRateLimiter>();
            serviceCollection.TryAddSingleton<
                IRateLimitDescriptorCatalog,
                DefaultRateLimitDescriptorCatalog
            >();
            serviceCollection.TryAddSingleton<
                IRateLimitSurfaceCatalog,
                DefaultRateLimitSurfaceCatalog
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IRootEndpointGroupConvention,
                RateLimitRootEndpointGroupConvention
            >();

            return serviceCollection.NewBuilder<RateLimitingLibrary>();
        }
    }
}
