// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.AspNetCore;

/// <summary>
/// Provides the default implementation of the <see cref="IRateLimitingMetadata"/> abstraction, which
/// <c>WithRateLimiting(surface)</c> and <c>WithoutRateLimiting()</c> add to an endpoint or a group.
/// </summary>
// See ADR-1246.
[PublicAPI]
public sealed class RateLimitingMetadata : IRateLimitingMetadata
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RateLimitingMetadata"/> class.
    /// </summary>
    /// <param name="surface">The name of the surface, or <see langword="null"/> when the endpoint is not
    /// limited.</param>
    private RateLimitingMetadata(string? surface) => Surface = surface;

    /// <summary>
    /// Gets the metadata that opts an endpoint out of rate limiting.
    /// </summary>
    public static RateLimitingMetadata Disabled { get; } = new(surface: null);

    /// <inheritdoc />
    public string? Surface { get; }

    /// <summary>
    /// Creates the metadata that names the surface whose limits count an endpoint's requests.
    /// </summary>
    /// <param name="surface">The name of the surface.</param>
    /// <returns>The <see cref="RateLimitingMetadata"/> that names <paramref name="surface"/>.</returns>
    public static RateLimitingMetadata ForSurface(string surface)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(surface);
        return new RateLimitingMetadata(surface);
    }
}
