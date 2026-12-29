// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Management.RateLimiting;

/// <summary>
/// The <c>api</c> rate-limit surface of the management API: a request's limits are counted in the host scope, since the
/// management API serves no tenant, and a refusal's body is the problem document of
/// <see cref="ManagementRateLimitRefusal"/>.
/// </summary>
/// <param name="hostScopes">The provider of the host scope.</param>
// See ADR-1246.
internal sealed class ManagementRateLimitSurface(IHostRateLimitScopeProvider hostScopes)
    : IRateLimitSurface
{
    /// <summary>
    /// Gets the host scope of the surface, which counts every management request.
    /// </summary>
    private RateLimitScope Scope { get; } = hostScopes.GetScope(ManagementRateLimits.Surface);

    /// <inheritdoc />
    public string Name => ManagementRateLimits.Surface;

    /// <inheritdoc />
    public ValueTask<RateLimitScope?> GetScopeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<RateLimitScope?>(Scope);

    /// <inheritdoc />
    public IResult? GetRefusalBody(HttpContext httpContext, TimeSpan retryAfter) =>
        ManagementRateLimitRefusal.Create(httpContext, retryAfter);
}
