// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides the default implementation of <see cref="IRateLimitSurfaceCatalog"/> over the registered
/// <see cref="IRateLimitSurface"/> instances.
/// </summary>
/// <remarks>
/// The catalog is built when it is first resolved, as the host starts and its rate-limit surface check resolves it, and
/// throws an <see cref="InvalidOperationException"/> naming a surface that is registered twice or whose name is empty
/// or contains whitespace. <see cref="Get"/> throws one naming a surface an endpoint names and no package registers.
/// </remarks>
/// <param name="surfaces">The registered surfaces.</param>
// See ADR-1246.
internal sealed class DefaultRateLimitSurfaceCatalog(IEnumerable<IRateLimitSurface> surfaces)
    : IRateLimitSurfaceCatalog
{
    /// <summary>
    /// Gets the registered surfaces by their ordinal name.
    /// </summary>
    private FrozenDictionary<string, IRateLimitSurface> SurfacesByName { get; } =
        BuildCatalog(surfaces);

    /// <summary>
    /// Builds the registered surfaces by their ordinal name.
    /// </summary>
    /// <param name="surfaces">The registered surfaces.</param>
    /// <returns>The surfaces by their ordinal name.</returns>
    /// <exception cref="InvalidOperationException">A surface is registered more than once, or its name is empty or
    /// contains whitespace.</exception>
    private static FrozenDictionary<string, IRateLimitSurface> BuildCatalog(
        IEnumerable<IRateLimitSurface> surfaces
    )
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

        return surfacesByName.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public bool TryGet(string name, [NotNullWhen(true)] out IRateLimitSurface? surface) =>
        SurfacesByName.TryGetValue(name, out surface);

    /// <inheritdoc />
    public IRateLimitSurface Get(string name) =>
        TryGet(name, out var surface)
            ? surface
            : throw new InvalidOperationException(
                $"An endpoint names the rate-limit surface '{name}', and no package registers an IRateLimitSurface of that name."
            );
}
