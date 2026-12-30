// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NCode.Identity.RateLimiting.Options;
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
        /// Registers the rate-limiting library: the request rate limiter and the metrics it counts each judgement in,
        /// the catalogs of the registered rate-limit descriptors and surfaces, the rate-limit gate that
        /// <c>WithRateLimiting(surface)</c> adds, the convention that limits every root endpoint group
        /// <c>MapEndpointGroups()</c> maps by the surface its name names, the check that stops the host at start when
        /// an endpoint names a surface no package registers, and the host scope of the surfaces that serve no tenant,
        /// with the <see cref="RateLimitingOptions"/> that set its limits, validated when the host starts. The limiter
        /// counts through the <see cref="NCode.Coordination.ICounterService"/> the composition root registers, so the
        /// limits hold across every node that shares its coordination store.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> for the rate-limiting library so that calls can be
        /// chained.</returns>
        [PublicAPI]
        public IServiceBuilder<RateLimitingLibrary> AddRateLimitingServices()
        {
            ArgumentNullException.ThrowIfNull(serviceCollection);

            serviceCollection.TryAddSingleton(TimeProvider.System);
            serviceCollection.AddMetrics();
            serviceCollection.TryAddSingleton<RateLimitJudgementMetrics>();
            serviceCollection.TryAddSingleton<IRequestRateLimiter, DefaultRequestRateLimiter>();
            serviceCollection.TryAddSingleton<
                IRateLimitDescriptorCatalog,
                DefaultRateLimitDescriptorCatalog
            >();
            serviceCollection.TryAddSingleton<
                IRateLimitSurfaceCatalog,
                DefaultRateLimitSurfaceCatalog
            >();
            serviceCollection.TryAddSingleton<IRateLimitGate, DefaultRateLimitGate>();
            serviceCollection.TryAddSingleton<
                IHostRateLimitScopeProvider,
                DefaultHostRateLimitScopeProvider
            >();
            serviceCollection.AddOptionsValidator<
                RateLimitingOptions,
                RateLimitingOptionsValidator
            >();
            serviceCollection.AddOptions<RateLimitingOptions>().ValidateOnStart();
            serviceCollection.TryAddEnumerableSingleton<
                IRootEndpointGroupConvention,
                RateLimitRootEndpointGroupConvention
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IHostedService,
                RateLimitSurfaceStartupCheck
            >();

            return serviceCollection.NewBuilder<RateLimitingLibrary>();
        }

        /// <summary>
        /// Registers the rate-limiting library as the overload without a configuration does, and binds the
        /// <see cref="RateLimitingOptions"/> that set the host scope's limits strictly from the top-level
        /// <c>RateLimiting</c> section of <paramref name="configuration"/>, so a key that maps to no option, or a limit
        /// that names no registered descriptor, stops the host as it starts.
        /// </summary>
        /// <param name="configuration">The <see cref="IConfiguration"/> holding the <c>RateLimiting</c>
        /// section.</param>
        /// <returns>The <see cref="IServiceBuilder{T}"/> for the rate-limiting library so that calls can be
        /// chained.</returns>
        [PublicAPI]
        public IServiceBuilder<RateLimitingLibrary> AddRateLimitingServices(
            IConfiguration configuration
        )
        {
            ArgumentNullException.ThrowIfNull(serviceCollection);
            ArgumentNullException.ThrowIfNull(configuration);

            var builder = serviceCollection.AddRateLimitingServices();
            var section = configuration.GetSection(RateLimitingOptions.SectionName);
            serviceCollection.AddStrictOptions<RateLimitingOptions>(section);

            return builder;
        }
    }
}
