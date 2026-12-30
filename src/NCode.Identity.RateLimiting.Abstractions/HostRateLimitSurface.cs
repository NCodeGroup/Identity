// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Names a rate-limit surface that the host scope judges, the scope of the surfaces that serve no tenant. A package
/// registers one as a singleton for each such surface it registers, so the host scope serves only the surfaces
/// registered this way, and a limit the host's configuration sets for a rate limit that counts none of them stops the
/// host as it starts, as does a registration that names a surface no package registers.
/// </summary>
// See ADR-1246.
[PublicAPI]
public sealed class HostRateLimitSurface
{
    /// <summary>
    /// Gets the name of the surface, the <see cref="IRateLimitSurface.Name"/> of a surface the host scope judges.
    /// </summary>
    public required string Name { get; init; }
}
