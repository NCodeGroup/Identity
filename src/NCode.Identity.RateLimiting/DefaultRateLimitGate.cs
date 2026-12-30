// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// The <see cref="IRateLimitGate"/> that judges the <see cref="RateLimitStages.Request"/> stage of the surface an
/// endpoint's last <see cref="IRateLimitingMetadata"/> names, before minimal APIs bind the endpoint's parameters, and
/// any stage another package asks it to judge, and answers a refused request with a
/// <see cref="RateLimitRefusalResult"/> before any endpoint work, whose body is the one the surface writes or, when it
/// writes none, a problem document whose <c>retryAfterSeconds</c> member repeats <c>Retry-After</c>. An endpoint that
/// names no surface, or opts out, is not judged, and each stage of a surface is judged once for a request, by the first
/// call that finds its scope, so a gate that runs before the one that resolves what the surface counts in, such as a
/// root group's before a child group's, leaves the request to the later gate. A request that an error handler
/// re-executes counts once in each surface whose endpoints it runs.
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
    /// Gets the key that, with the names of a surface and a stage, a request records in <see cref="HttpContext.Items"/>
    /// once a gate judged the surface's stage.
    /// </summary>
    private static object JudgedKey { get; } = new();

    /// <summary>
    /// Gets the catalog of the registered surfaces.
    /// </summary>
    private IRateLimitSurfaceCatalog Surfaces { get; } = surfaces;

    /// <summary>
    /// Gets the request rate limiter that judges a stage.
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
    public ValueTask<IResult?> InvokeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    ) => JudgeAsync(httpContext, RateLimitStages.Request, subject: null, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<IResult?> JudgeAsync(
        HttpContext httpContext,
        string stage,
        object? subject,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);

        var endpoint = httpContext.GetEndpoint();
        if (endpoint.RateLimiting?.Surface is not { } surfaceName)
            return null;

        var judgedStageKey = (JudgedKey, surfaceName, stage);
        if (httpContext.Items.ContainsKey(judgedStageKey))
            return null;

        var surface = Surfaces.Get(surfaceName);
        var scope = await surface.GetScopeAsync(httpContext, cancellationToken);
        if (scope is null)
            return null;

        // The stage is judged here, so a later gate leaves it be; a gate that found no scope left it to a later one.
        httpContext.Items[judgedStageKey] = true;

        var context = new RateLimitContext
        {
            HttpContext = httpContext,
            Surface = surfaceName,
            Subject = subject,
        };
        var decision = await RateLimiter.AcquireAsync(stage, context, scope, cancellationToken);
        if (decision.RetryAfter is not { } retryAfter)
            return null;

        var body =
            surface.GetRefusalBody(httpContext, retryAfter)
            ?? CreateProblem(httpContext, retryAfter);
        return new RateLimitRefusalResult(retryAfter, body);
    }
}
