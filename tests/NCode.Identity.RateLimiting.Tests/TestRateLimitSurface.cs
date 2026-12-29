// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;

namespace NCode.Identity.RateLimiting.Tests;

/// <summary>
/// A rate-limit surface of a test that counts every request in one scope and answers a refusal with
/// <see cref="RefusalBody"/>.
/// </summary>
/// <param name="name">The name of the surface.</param>
/// <param name="scope">The scope every request is counted in.</param>
internal sealed class TestRateLimitSurface(string name, RateLimitScope scope) : IRateLimitSurface
{
    /// <summary>
    /// The body of the answer to a refused request.
    /// </summary>
    public const string RefusalBody = "refused";

    /// <summary>
    /// Gets the scope every request is counted in.
    /// </summary>
    private RateLimitScope Scope { get; } = scope;

    /// <inheritdoc />
    public string Name { get; } = name;

    /// <inheritdoc />
    public ValueTask<RateLimitScope?> GetScopeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<RateLimitScope?>(Scope);

    /// <inheritdoc />
    public IResult? GetRefusalBody(HttpContext httpContext, TimeSpan retryAfter) =>
        Results.Text(RefusalBody);
}
