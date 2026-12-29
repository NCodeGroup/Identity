// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace NCode.Identity.AspNetCore;

/// <summary>
/// Provides extension methods that opt an endpoint or a route group out of rate limiting, and read the
/// <see cref="RateLimitingMetadata"/> of an endpoint.
/// </summary>
// See ADR-1246.
[PublicAPI]
public static class RateLimitingEndpointConventionBuilderExtensions
{
    /// <param name="builder">The <see cref="IEndpointConventionBuilder"/> instance.</param>
    /// <typeparam name="TBuilder">The type of the <see cref="IEndpointConventionBuilder"/> instance.</typeparam>
    extension<TBuilder>(TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        /// <summary>
        /// Opts the endpoints of the <see cref="IEndpointConventionBuilder"/> out of rate limiting: no surface's limits
        /// count their requests. A later <c>WithRateLimiting</c> on a child group or an endpoint limits it again.
        /// </summary>
        /// <returns>The <see cref="IEndpointConventionBuilder"/> instance for method chaining.</returns>
        public TBuilder WithoutRateLimiting()
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.WithMetadata(RateLimitingMetadata.Disabled);
            return builder;
        }
    }

    /// <param name="endpoint">The <see cref="Endpoint"/> instance, or <see langword="null"/> when none is
    /// selected.</param>
    extension(Endpoint? endpoint)
    {
        /// <summary>
        /// Gets the last <see cref="RateLimitingMetadata"/> of the endpoint, which names the surface whose limits count
        /// its requests or opts it out, or <see langword="null"/> when the endpoint names neither.
        /// </summary>
        public RateLimitingMetadata? RateLimiting =>
            endpoint?.Metadata.GetMetadata<RateLimitingMetadata>();
    }
}
