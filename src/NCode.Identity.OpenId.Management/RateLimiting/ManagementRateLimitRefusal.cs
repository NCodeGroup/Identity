// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.OpenId.Management.RateLimiting;

/// <summary>
/// Creates the answer to a management request a rate limit refuses: a <c>429 Too Many Requests</c> problem document
/// whose <c>retryAfterSeconds</c> member repeats <c>Retry-After</c>, with <c>Cache-Control: no-store</c>.
/// </summary>
// See ADR-1246 and ADR-1483.
internal static class ManagementRateLimitRefusal
{
    /// <summary>
    /// Creates the answer to a refused management request, and sets its <c>Retry-After</c> and <c>Cache-Control</c>
    /// headers.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> whose response receives the headers.</param>
    /// <param name="retryAfter">How long the caller waits before retrying.</param>
    /// <returns>The <see cref="ProblemHttpResult"/> that writes the problem document.</returns>
    public static ProblemHttpResult Create(HttpContext httpContext, TimeSpan retryAfter)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        httpContext.Response.Headers.CacheControl = CacheControlHeaderValue.NoStoreString;
        var problem = new ProblemDetails
        {
            Title = "Too Many Requests",
            Detail =
                "The request is over a management rate limit. Retry it after the wait Retry-After gives.",
            Status = StatusCodes.Status429TooManyRequests,
        };
        return RetryAfterProblem.Create(httpContext, retryAfter, problem);
    }
}
