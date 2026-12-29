// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.AspNetCore;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.Bff.RateLimiting;

/// <summary>
/// The <c>bff</c> rate-limit surface of the backend for frontend: a request's limits are counted in the host scope,
/// since the BFF serves no tenant, and a refused page navigation is answered with <see cref="BffRateLimitPage"/>, a
/// page a browser shows. A refused request that is not a page navigation, such as a frontend's API call, or that
/// carries no <c>Sec-Fetch-Mode</c>, as a client that sends no Fetch Metadata does, gets the gate's problem document.
/// </summary>
/// <param name="hostScopes">The provider of the host scope.</param>
internal sealed class BffRateLimitSurface(IHostRateLimitScopeProvider hostScopes)
    : IRateLimitSurface
{
    /// <summary>
    /// Gets the host scope of the surface, which counts every request the surface judges.
    /// </summary>
    private RateLimitScope Scope { get; } = hostScopes.GetScope(BffRateLimits.Surface);

    /// <inheritdoc />
    public string Name => BffRateLimits.Surface;

    /// <inheritdoc />
    public ValueTask<RateLimitScope?> GetScopeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<RateLimitScope?>(Scope);

    /// <inheritdoc />
    public IResult? GetRefusalBody(HttpContext httpContext, TimeSpan retryAfter)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        // Every browser that renders the page sends Sec-Fetch-Mode, so a request without it is a client that reads the
        // problem document.
        if (httpContext.Request.IsNavigation() is not true)
            return null;

        return new BffRateLimitPage(retryAfter);
    }
}
