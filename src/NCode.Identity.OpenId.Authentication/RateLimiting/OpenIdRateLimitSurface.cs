// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Results;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// The <c>openid</c> rate-limit surface of the OpenID protocol endpoints: a request's limits are counted in the scope
/// of the tenant the environment gate resolved, and a refusal's body is the protocol error
/// <c>temporarily_unavailable</c>.
/// </summary>
/// <param name="rateLimiter">The tenant rate limiter that creates a request's tenant scope.</param>
// See ADR-1246.
internal sealed class OpenIdRateLimitSurface(ITenantRateLimiter rateLimiter) : IRateLimitSurface
{
    /// <summary>
    /// Gets the tenant rate limiter that creates a request's tenant scope.
    /// </summary>
    private ITenantRateLimiter RateLimiter { get; } = rateLimiter;

    /// <inheritdoc />
    public string Name => OpenIdRateLimitSurfaces.OpenId;

    /// <inheritdoc />
    public ValueTask<RateLimitScope?> GetScopeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        // The environment gate publishes the context; without it the request has no tenant to count in.
        var feature = httpContext.Features.Get<IOpenIdContextFeature>();
        var scope = feature is null
            ? null
            : RateLimiter.CreateScope(feature.OpenIdContext, client: null);
        return ValueTask.FromResult(scope);
    }

    /// <inheritdoc />
    public IResult? GetRefusalBody(HttpContext httpContext, TimeSpan retryAfter)
    {
        var feature = httpContext.Features.Get<IOpenIdContextFeature>();
        return feature is null
            ? null
            : RateLimitErrors.Refuse(feature.OpenIdContext, retryAfter).AsHttpResult();
    }
}
