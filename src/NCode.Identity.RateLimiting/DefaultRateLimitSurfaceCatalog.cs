// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides the default implementation of <see cref="IRateLimitSurfaceCatalog"/> over the registered
/// <see cref="IRateLimitSurface"/> instances.
/// </summary>
/// <remarks>
/// The catalog is built on its first use, the first request the rate-limit gate judges, and throws an
/// <see cref="InvalidOperationException"/> naming a surface that is registered twice or whose name is empty or contains
/// whitespace. <see cref="Get"/> throws one naming a surface an endpoint names and no package registers.
/// </remarks>
// See ADR-1246.
internal sealed class DefaultRateLimitSurfaceCatalog : IRateLimitSurfaceCatalog
{
    /// <summary>
    /// Gets the registered surfaces by their ordinal name.
    /// </summary>
    private FrozenDictionary<string, IRateLimitSurface> SurfacesByName { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultRateLimitSurfaceCatalog"/> class.
    /// </summary>
    /// <param name="surfaces">The registered surfaces.</param>
    public DefaultRateLimitSurfaceCatalog(IEnumerable<IRateLimitSurface> surfaces)
    {
        var surfacesByName = new Dictionary<string, IRateLimitSurface>(StringComparer.Ordinal);
        foreach (var surface in surfaces)
        {
            var name = surface.Name;
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsWhiteSpace))
                throw new InvalidOperationException(
                    $"The rate-limit surface '{name}' has a name that is empty or contains whitespace."
                );

            if (!surfacesByName.TryAdd(name, surface))
                throw new InvalidOperationException(
                    $"The rate-limit surface '{name}' is registered more than once."
                );
        }

        SurfacesByName = surfacesByName.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public IRateLimitSurface Get(string name) =>
        SurfacesByName.TryGetValue(name, out var surface)
            ? surface
            : throw new InvalidOperationException(
                $"An endpoint names the rate-limit surface '{name}', and no package registers an IRateLimitSurface of that name."
            );
}
