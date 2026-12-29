// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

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
}
