// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Builder;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides the extension method that limits the endpoints of an endpoint or a route group by a surface's rate limits.
/// </summary>
// See ADR-1246.
[PublicAPI]
public static class RateLimitGateConventionBuilderExtensions
{
    /// <param name="builder">The <see cref="IEndpointConventionBuilder"/> instance.</param>
    /// <typeparam name="TBuilder">The type of the <see cref="IEndpointConventionBuilder"/> instance.</typeparam>
    extension<TBuilder>(TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        /// <summary>
        /// Limits the endpoints of the <see cref="IEndpointConventionBuilder"/> by the rate limits of a surface: it
        /// names the surface in their <see cref="RateLimitingMetadata"/> and adds the <see cref="IRateLimitGate"/>,
        /// which judges the surface's <see cref="RateLimitStages.Request"/> stage before the endpoint binds its
        /// parameters, after the gates added before it and before those added after it. The rate-limiting library
        /// registers the gate. A later <c>WithoutRateLimiting()</c> on a child group or an endpoint opts it out.
        /// </summary>
        /// <param name="surface">The name of the surface whose limits count the requests, which an
        /// <see cref="IRateLimitSurface"/> registers.</param>
        /// <returns>The <see cref="IEndpointConventionBuilder"/> instance for method chaining.</returns>
        public TBuilder WithRateLimiting(string surface)
        {
            ArgumentNullException.ThrowIfNull(builder);
            var metadata = RateLimitingMetadata.ForSurface(surface);

            builder.WithMetadata(metadata);
            builder.AddEndpointGate<TBuilder, IRateLimitGate>();
            return builder;
        }
    }
}
