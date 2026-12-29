// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides the registered <see cref="IRateLimitSurface"/> instances by name.
/// </summary>
// See ADR-1246.
internal interface IRateLimitSurfaceCatalog
{
    /// <summary>
    /// Gets the surface an endpoint names.
    /// </summary>
    /// <param name="name">The name of the surface.</param>
    /// <returns>The <see cref="IRateLimitSurface"/> registered under <paramref name="name"/>.</returns>
    /// <exception cref="InvalidOperationException">No surface is registered under <paramref name="name"/>.</exception>
    IRateLimitSurface Get(string name);

    /// <summary>
    /// Gets the surface registered under a name, if any.
    /// </summary>
    /// <param name="name">The name of the surface.</param>
    /// <param name="surface">The <see cref="IRateLimitSurface"/> registered under <paramref name="name"/>, or
    /// <see langword="null"/> when none is.</param>
    /// <returns><see langword="true"/> when a surface is registered under <paramref name="name"/>; otherwise,
    /// <see langword="false"/>.</returns>
    bool TryGet(string name, [NotNullWhen(true)] out IRateLimitSurface? surface);
}
