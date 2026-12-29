// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Builder;

namespace NCode.Identity.AspNetCore;

/// <summary>
/// Provides the extension method that opts an endpoint or a route group out of rate limiting.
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
}
