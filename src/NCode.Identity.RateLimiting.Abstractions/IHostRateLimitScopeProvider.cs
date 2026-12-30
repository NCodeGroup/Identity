// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides the host scope, the <see cref="RateLimitScope"/> of a surface that serves no tenant: its counters lie in
/// the host's keyspace, a limit is the one the host's configuration sets for the descriptor's name or else the
/// descriptor's default limit, it has no overage, and it records no usage. A surface without a tenant gives it as the
/// scope of each request, so the <see cref="IRateLimitGate"/> counts every stage of the surface's endpoints in it, and
/// a package that judges a stage outside any endpoint passes it to <see cref="IRequestRateLimiter.AcquireAsync"/>.
/// </summary>
// See ADR-1246.
[PublicAPI]
public interface IHostRateLimitScopeProvider
{
    /// <summary>
    /// Gets the host scope of a surface.
    /// </summary>
    /// <param name="surface">The name of the surface whose requests the scope counts, which a refusal is logged
    /// with.</param>
    /// <returns>The host scope of <paramref name="surface"/>.</returns>
    /// <exception cref="InvalidOperationException">No registered <see cref="HostRateLimitSurface"/> names
    /// <paramref name="surface"/>.</exception>
    RateLimitScope GetScope(string surface);
}
