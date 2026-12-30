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
/// or contains whitespace, or a <see cref="HostRateLimitSurface"/> whose name no registered surface has, so the
/// registry of the host scope's surfaces names only registered surfaces. A surface that takes its host scope as it is
/// created, as every host surface of the family does, stops the host as the catalog creates it when no
/// <see cref="HostRateLimitSurface"/> names it. <see cref="Get"/> throws one naming a surface an endpoint names and no
/// package registers.
/// </remarks>
/// <param name="surfaces">The registered surfaces.</param>
/// <param name="hostSurfaces">The registered surfaces the host scope judges.</param>
// See ADR-1246.
internal sealed class DefaultRateLimitSurfaceCatalog(
    IEnumerable<IRateLimitSurface> surfaces,
    IEnumerable<HostRateLimitSurface> hostSurfaces
) : IRateLimitSurfaceCatalog
{
    /// <summary>
    /// Gets the registered surfaces by their ordinal name.
    /// </summary>
    private FrozenDictionary<string, IRateLimitSurface> SurfacesByName { get; } =
        BuildCatalog(surfaces, hostSurfaces);

    /// <summary>
    /// Builds the registered surfaces by their ordinal name, and checks that each surface the host scope judges is one
    /// of them.
    /// </summary>
    /// <param name="surfaces">The registered surfaces.</param>
    /// <param name="hostSurfaces">The registered surfaces the host scope judges.</param>
    /// <returns>The surfaces by their ordinal name.</returns>
    /// <exception cref="InvalidOperationException">A surface is registered more than once, or its name is empty or
    /// contains whitespace, or a <see cref="HostRateLimitSurface"/> names no registered surface.</exception>
    private static FrozenDictionary<string, IRateLimitSurface> BuildCatalog(
        IEnumerable<IRateLimitSurface> surfaces,
        IEnumerable<HostRateLimitSurface> hostSurfaces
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

        foreach (var hostSurface in hostSurfaces)
        {
            var name = hostSurface.Name;
            if (name is null || !surfacesByName.ContainsKey(name))
                throw new InvalidOperationException(
                    $"The HostRateLimitSurface '{name}' names no registered rate-limit surface: the package that registers it registers an IRateLimitSurface of that name."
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
