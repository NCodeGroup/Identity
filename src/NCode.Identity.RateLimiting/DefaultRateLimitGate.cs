// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// The <see cref="IRateLimitGate"/> that judges the <see cref="RateLimitStages.Request"/> stage of the surface an
/// endpoint's last <see cref="RateLimitingMetadata"/> names, before minimal APIs bind the endpoint's parameters, and
/// answers a refused request with a <see cref="RateLimitRefusalResult"/> before any endpoint work, whose body is the
/// one the surface writes or, when it writes none, a problem document whose <c>retryAfterSeconds</c> member repeats
/// <c>Retry-After</c>. An endpoint that names no surface, or opts out, is not judged, and a request is judged once, at
/// the first gate that finds its scope, so a gate that runs before the one that resolves what the surface counts in,
/// such as a root group's before a child group's, leaves the request to the later gate.
/// </summary>
/// <param name="surfaces">The catalog of the registered surfaces.</param>
/// <param name="rateLimiter">The request rate limiter.</param>
// See ADR-1246.
internal sealed class DefaultRateLimitGate(
    IRateLimitSurfaceCatalog surfaces,
    IRequestRateLimiter rateLimiter
) : IRateLimitGate
{
    /// <summary>
    /// Gets the key under which a request records in <see cref="HttpContext.Items"/> that a gate judged it.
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

    /// <summary>
    /// Creates the body of a refusal whose surface writes none: a <c>Too Many Requests</c> problem document whose
    /// <c>retryAfterSeconds</c> member repeats <c>Retry-After</c>, as <see cref="RetryAfterProblem"/> writes it.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> of the refused request.</param>
    /// <param name="retryAfter">How long the caller waits before retrying.</param>
    /// <returns>The <see cref="IResult"/> that writes the problem document.</returns>
    private static IResult CreateProblem(HttpContext httpContext, TimeSpan retryAfter)
    {
        var problem = new ProblemDetails
        {
            Title = "Too Many Requests",
            Detail = "The request is over a rate limit. Retry it after the wait Retry-After gives.",
            Status = StatusCodes.Status429TooManyRequests,
        };
        return RetryAfterProblem.Create(httpContext, retryAfter, problem);
    }

    /// <inheritdoc />
    public async ValueTask<IResult?> InvokeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        if (httpContext.Items.ContainsKey(JudgedKey))
            return null;

        var endpoint = httpContext.GetEndpoint();
        if (endpoint.RateLimiting?.Surface is not { } surfaceName)
            return null;

        var surface = Surfaces.Get(surfaceName);
        var scope = await surface.GetScopeAsync(httpContext, cancellationToken);
        if (scope is null)
            return null;

        // The request is judged here, so a later gate leaves it be; a gate that found no scope left it to a later one.
        httpContext.Items[JudgedKey] = true;

        var context = new RateLimitContext { HttpContext = httpContext, Surface = surfaceName };
        var decision = await RateLimiter.AcquireAsync(
            RateLimitStages.Request,
            context,
            scope,
            cancellationToken
        );
        if (decision.RetryAfter is not { } retryAfter)
            return null;

        var body =
            surface.GetRefusalBody(httpContext, retryAfter)
            ?? CreateProblem(httpContext, retryAfter);
        return new RateLimitRefusalResult(retryAfter, body);
    }
}
