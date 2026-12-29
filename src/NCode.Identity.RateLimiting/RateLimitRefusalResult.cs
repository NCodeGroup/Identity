// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// The answer to a request a rate limit refuses: <c>429 Too Many Requests</c> (RFC 6585 §4), a <c>Retry-After</c> in
/// whole seconds (RFC 9110 §10.2.3), rounded up and at least 1, and <c>Cache-Control: no-store</c>, followed by the
/// body the request's surface writes, when it writes one.
/// </summary>
/// <param name="retryAfter">How long the caller waits before retrying.</param>
/// <param name="body">The result that writes the surface's body, or <see langword="null"/> for none.</param>
// See ADR-1246.
internal sealed class RateLimitRefusalResult(TimeSpan retryAfter, IResult? body) : IResult
{
    /// <summary>
    /// Gets how long the caller waits before retrying.
    /// </summary>
    public TimeSpan RetryAfter { get; } = retryAfter;

    /// <summary>
    /// Gets the result that writes the surface's body, or <see langword="null"/> for none.
    /// </summary>
    public IResult? Body { get; } = body;

    /// <summary>
    /// Gets the value of the <c>Retry-After</c> header: the whole seconds of <see cref="RetryAfter"/>, rounded up and
    /// at least 1, so the caller is never told to retry at once.
    /// </summary>
    public string RetryAfterSeconds
    {
        get
        {
            var ceiling = Math.Ceiling(RetryAfter.TotalSeconds);
            var seconds = Math.Max(1L, (long)ceiling);
            return seconds.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <inheritdoc />
    public Task ExecuteAsync(HttpContext httpContext)
    {
        var response = httpContext.Response;
        response.StatusCode = StatusCodes.Status429TooManyRequests;
        response.Headers[HeaderNames.RetryAfter] = RetryAfterSeconds;
        response.Headers[HeaderNames.CacheControl] = CacheControlHeaderValue.NoStoreString;

        return Body?.ExecuteAsync(httpContext) ?? Task.CompletedTask;
    }
}
