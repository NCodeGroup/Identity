// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Contexts;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Provides the default <see cref="ITenantRateLimitScopeProvider"/>: the scope the tenant rate limiter creates for a
/// request judged before any client authenticates, so a limit is read from the tenant's settings.
/// </summary>
/// <param name="rateLimiter">The tenant rate limiter that creates the scope.</param>
// See ADR-1246.
internal sealed class DefaultTenantRateLimitScopeProvider(ITenantRateLimiter rateLimiter)
    : ITenantRateLimitScopeProvider
{
    /// <summary>
    /// Gets the tenant rate limiter that creates the scope.
    /// </summary>
    private ITenantRateLimiter RateLimiter { get; } = rateLimiter;

    /// <inheritdoc />
    public RateLimitScope GetScope(OpenIdContext openIdContext)
    {
        ArgumentNullException.ThrowIfNull(openIdContext);

        return RateLimiter.CreateScope(openIdContext, client: null);
    }
}
