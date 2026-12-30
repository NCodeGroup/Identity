// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// The <see cref="IEndpointGate"/> that judges the <see cref="RateLimitStages.Request"/> stage of the surface an
/// endpoint names, before minimal APIs bind the endpoint's parameters, and answers a request it refuses
/// <c>429 Too Many Requests</c>. <c>WithRateLimiting(surface)</c> adds it to an endpoint or a group, and the
/// rate-limiting library registers its implementation, so a package that holds only these contracts limits its own
/// endpoints. A package that judges another stage of the surface, such as once it knows the request's caller, or that
/// must judge a request before its endpoint is reached, calls the gate itself.
/// </summary>
// See ADR-1246.
[PublicAPI]
public interface IRateLimitGate : IEndpointGate
{
    /// <summary>
    /// Judges a stage of the surface the request's endpoint names, in the scope the surface gives the request, and
    /// answers a request it refuses as the gate answers the <see cref="RateLimitStages.Request"/> stage. A request is
    /// not judged when its endpoint names no surface or opts out, or when the surface gives it no scope. Each stage of
    /// a surface is judged once for a request: a later call for a judged stage, whoever makes it, lets the request
    /// through.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> of the request.</param>
    /// <param name="stage">The name of the stage to judge, such as one of the <see cref="RateLimitStages"/>.</param>
    /// <param name="subject">The caller the stage has authenticated, which the stage's descriptors read from
    /// <see cref="RateLimitContext.Subject"/>, or <see langword="null"/> for a stage that is judged before its caller
    /// authenticates.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="IResult"/> that answers a refused request, or <see langword="null"/> when the request
    /// goes on.</returns>
    ValueTask<IResult?> JudgeAsync(
        HttpContext httpContext,
        string stage,
        object? subject,
        CancellationToken cancellationToken
    );
}
