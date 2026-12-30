// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// A surface whose endpoints the rate-limit gate judges: the scope each request's limits are counted in, and the body
/// of the answer to a request it refuses. A package registers one for each surface it names, and the gate selects it by
/// <see cref="Name"/>, the name an endpoint's <see cref="IRateLimitingMetadata"/> gives, such as the one
/// <c>WithRateLimiting(surface)</c> adds. The gate itself answers a refusal <c>429 Too Many Requests</c> with
/// <c>Retry-After</c> and <c>Cache-Control: no-store</c>, whatever the surface.
/// </summary>
// See ADR-1246.
[PublicAPI]
public interface IRateLimitSurface
{
    /// <summary>
    /// Gets the name of the surface, unique among the registered surfaces, which the descriptors that count its
    /// requests name in <see cref="RateLimitDescriptor.Surfaces"/>.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Gets the scope a request's limits are counted in.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> of the request.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="RateLimitScope"/> of the request, or <see langword="null"/> when the request has none,
    /// so it is admitted uncounted.</returns>
    ValueTask<RateLimitScope?> GetScopeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gets the result that writes the body of the answer to a request a limit refuses. The gate sets the status code
    /// and the <c>Retry-After</c> and <c>Cache-Control</c> headers before the result runs.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> of the request.</param>
    /// <param name="retryAfter">How long the caller waits before retrying.</param>
    /// <returns>The <see cref="IResult"/> that writes the body, or <see langword="null"/> for the gate's
    /// <c>Too Many Requests</c> problem document, whose <c>retryAfterSeconds</c> member repeats
    /// <c>Retry-After</c>.</returns>
    IResult? GetRefusalBody(HttpContext httpContext, TimeSpan retryAfter);
}
