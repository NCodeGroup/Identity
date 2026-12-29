// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.Bff.RateLimiting;

/// <summary>
/// The <c>bff-backchannel-logout</c> rate-limit surface of the backend for frontend: the back-channel logout endpoint's
/// requests, which the provider sends server to server, are counted in the host scope apart from the <c>bff</c>
/// surface's, so the other requests from the provider's address never refuse a logout notification. A refused request
/// gets the gate's problem document, since no browser calls the endpoint.
/// </summary>
/// <param name="hostScopes">The provider of the host scope.</param>
internal sealed class BffBackChannelLogoutRateLimitSurface(IHostRateLimitScopeProvider hostScopes)
    : IRateLimitSurface
{
    /// <summary>
    /// Gets the host scope of the surface, which counts every request the surface judges.
    /// </summary>
    private RateLimitScope Scope { get; } =
        hostScopes.GetScope(BffRateLimits.BackChannelLogoutSurface);

    /// <inheritdoc />
    public string Name => BffRateLimits.BackChannelLogoutSurface;

    /// <inheritdoc />
    public ValueTask<RateLimitScope?> GetScopeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<RateLimitScope?>(Scope);

    /// <inheritdoc />
    public IResult? GetRefusalBody(HttpContext httpContext, TimeSpan retryAfter) => null;
}
