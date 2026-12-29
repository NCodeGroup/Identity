// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NCode.Identity.AspNetCore;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Setup.RateLimiting;

/// <summary>
/// The <c>setup</c> rate-limit surface of the one-time setup: a setup attempt, a token check or a root creation, is
/// counted in the host scope, since setup runs before any tenant exists, and a refusal's body is a problem document
/// whose detail tells the setup wizard how many seconds to wait. The pages, their assets and the status are not
/// counted, and neither is a request the setup surface does not serve, such as any request once the instance is
/// initialized, which the handler answers <c>404</c> as if the surface did not exist.
/// </summary>
/// <param name="hostScopes">The provider of the host scope.</param>
/// <param name="surfaceGate">The gate that decides whether the setup surface is served.</param>
// See ADR-1246 and ADR-1512.
internal sealed class SetupRateLimitSurface(
    IHostRateLimitScopeProvider hostScopes,
    ISetupSurfaceGate surfaceGate
) : IRateLimitSurface
{
    /// <summary>
    /// Gets the host scope of the surface, which counts every setup attempt.
    /// </summary>
    private RateLimitScope Scope { get; } = hostScopes.GetScope(SetupRateLimits.Surface);

    /// <summary>
    /// Gets the gate that decides whether the setup surface is served.
    /// </summary>
    private ISetupSurfaceGate SurfaceGate { get; } = surfaceGate;

    /// <inheritdoc />
    public string Name => SetupRateLimits.Surface;

    /// <summary>
    /// Words the problem detail that tells a refused setup attempt how many whole seconds to wait.
    /// </summary>
    /// <param name="seconds">The whole seconds to wait.</param>
    /// <returns>The problem detail.</returns>
    internal static string GetRefusalDetail(long seconds) =>
        seconds == 1
            ? "Too many setup attempts. Try again in 1 second."
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Too many setup attempts. Try again in {seconds} seconds."
            );

    /// <inheritdoc />
    public async ValueTask<RateLimitScope?> GetScopeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        // Only a POST is a setup attempt: the token check and the root creation.
        if (!HttpMethods.IsPost(httpContext.Request.Method))
            return null;

        // A request the surface does not serve is answered 404 by the handler, uncounted, so the surface's limit never
        // shows that it exists.
        if (!await SurfaceGate.IsServedAsync(httpContext, cancellationToken))
            return null;

        return Scope;
    }

    /// <inheritdoc />
    public IResult? GetRefusalBody(HttpContext httpContext, TimeSpan retryAfter)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var seconds = RetryAfterProblem.GetWaitSeconds(retryAfter);
        var problem = new ProblemDetails
        {
            Title = "Too Many Requests",
            Detail = GetRefusalDetail(seconds),
            Status = StatusCodes.Status429TooManyRequests,
        };
        return RetryAfterProblem.Create(httpContext, retryAfter, problem);
    }
}
