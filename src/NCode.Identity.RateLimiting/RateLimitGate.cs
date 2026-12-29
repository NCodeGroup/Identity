// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// The <see cref="IEndpointGate"/> that judges the <see cref="RateLimitStages.Request"/> stage of the surface an
/// endpoint's last <see cref="RateLimitingMetadata"/> names, before minimal APIs bind the endpoint's parameters, and
/// answers a refused request with a <see cref="RateLimitRefusalResult"/> before any endpoint work. An endpoint that
/// names no surface, or opts out, is not judged, and a request is judged once, at the first gate an endpoint's
/// conventions add.
/// </summary>
/// <param name="surfaces">The catalog of the registered surfaces.</param>
/// <param name="rateLimiter">The request rate limiter.</param>
// See ADR-1246.
internal sealed class RateLimitGate(
    IRateLimitSurfaceCatalog surfaces,
    IRequestRateLimiter rateLimiter
) : IEndpointGate
{
    /// <summary>
    /// Gets the key under which a request records in <see cref="HttpContext.Items"/> that the gate judged it.
    /// </summary>
    private static object JudgedKey { get; } = new();

    /// <summary>
    /// Gets the catalog of the registered surfaces.
    /// </summary>
    private IRateLimitSurfaceCatalog Surfaces { get; } = surfaces;

    /// <summary>
    /// Gets the request rate limiter that judges the stage.
    /// </summary>
    private IRequestRateLimiter RateLimiter { get; } = rateLimiter;

    /// <inheritdoc />
    public async ValueTask<IResult?> InvokeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        if (!httpContext.Items.TryAdd(JudgedKey, true))
            return null;

        var endpoint = httpContext.GetEndpoint();
        if (endpoint.RateLimiting?.Surface is not { } surfaceName)
            return null;

        var surface = Surfaces.Get(surfaceName);
        var scope = await surface.GetScopeAsync(httpContext, cancellationToken);
        if (scope is null)
            return null;

        var context = new RateLimitContext { HttpContext = httpContext, Surface = surfaceName };
        var decision = await RateLimiter.AcquireAsync(
            RateLimitStages.Request,
            context,
            scope,
            cancellationToken
        );
        if (decision.RetryAfter is not { } retryAfter)
            return null;

        var body = surface.GetRefusalBody(httpContext, retryAfter);
        return new RateLimitRefusalResult(retryAfter, body);
    }
}
