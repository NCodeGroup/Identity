// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.GlobalDirectory.Server.RateLimiting;

/// <summary>
/// The <c>directory</c> rate-limit surface of the directory API: a request's limits are counted in the host scope,
/// since the directory serves no tenant, and a refusal's body is the problem document of
/// <see cref="DirectoryRateLimitRefusal"/>.
/// </summary>
/// <param name="hostScopes">The provider of the host scope.</param>
// See ADR-1246.
internal sealed class DirectoryRateLimitSurface(IHostRateLimitScopeProvider hostScopes)
    : IRateLimitSurface
{
    /// <summary>
    /// Gets the host scope of the surface, which counts every directory request.
    /// </summary>
    private RateLimitScope Scope { get; } = hostScopes.GetScope(DirectoryRateLimits.Surface);

    /// <inheritdoc />
    public string Name => DirectoryRateLimits.Surface;

    /// <inheritdoc />
    public ValueTask<RateLimitScope?> GetScopeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<RateLimitScope?>(Scope);

    /// <inheritdoc />
    public IResult? GetRefusalBody(HttpContext httpContext, TimeSpan retryAfter) =>
        DirectoryRateLimitRefusal.Create(httpContext, retryAfter);
}
