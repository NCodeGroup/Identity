// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.RateLimiting.Options;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides the default implementation of <see cref="IHostRateLimitScopeProvider"/>: the host scope of a surface counts
/// in the keyspace <see cref="CoordinationHostOptions"/> names followed by the segment <see cref="KeyspaceSegment"/>,
/// with the limits <see cref="RateLimitingOptions"/> sets. It serves only the surfaces a registered
/// <see cref="HostRateLimitSurface"/> names, and creates the scope of a surface once, so a request that asks for it
/// allocates nothing.
/// </summary>
/// <param name="hostOptions">The host's coordination options, which name its keyspace.</param>
/// <param name="options">The rate-limiting options, which set the host's limits.</param>
/// <param name="surfaces">The registered surfaces the host scope judges.</param>
/// <param name="logger">The logger each scope logs a refusal with.</param>
// See ADR-1246.
internal sealed class DefaultHostRateLimitScopeProvider(
    IOptions<CoordinationHostOptions> hostOptions,
    IOptions<RateLimitingOptions> options,
    IEnumerable<HostRateLimitSurface> surfaces,
    ILogger<HostRateLimitScope> logger
) : IHostRateLimitScopeProvider
{
    /// <summary>
    /// The segment that follows the host's keyspace segments in the keyspace of the host scope.
    /// </summary>
    public const string KeyspaceSegment = "rate-limits";

    /// <summary>
    /// Gets the keyspace every host scope counts in.
    /// </summary>
    private Keyspace Keyspace { get; } = CreateKeyspace(hostOptions.Value);

    /// <summary>
    /// Gets the limits the host sets, by the descriptor's name, as the options held them when the provider was created.
    /// </summary>
    private FrozenDictionary<string, int> Limits { get; } =
        options.Value.Limits.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Gets the names of the registered surfaces the host scope judges.
    /// </summary>
    private FrozenSet<string> Surfaces { get; } =
        surfaces.Select(static surface => surface.Name).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Gets the logger each scope logs a refusal with.
    /// </summary>
    private ILogger Logger { get; } = logger;

    /// <summary>
    /// Gets the host scopes created so far, by the surface's name.
    /// </summary>
    private ConcurrentDictionary<string, RateLimitScope> Scopes { get; } =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Creates the keyspace of the host scope from the host's coordination options.
    /// </summary>
    /// <param name="hostOptions">The host's coordination options.</param>
    /// <returns>The host's cluster and keyspace segments, followed by <see cref="KeyspaceSegment"/>.</returns>
    private static Keyspace CreateKeyspace(CoordinationHostOptions hostOptions) =>
        new(hostOptions.Cluster, [.. hostOptions.KeyspaceSegments, KeyspaceSegment]);

    /// <inheritdoc />
    public RateLimitScope GetScope(string surface)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(surface);

        if (!Surfaces.Contains(surface))
            throw new InvalidOperationException(
                $"The host rate-limit scope serves no surface '{surface}': the package that registers the surface registers a HostRateLimitSurface of that name."
            );

        return Scopes.GetOrAdd(
            surface,
            static (name, provider) => provider.CreateScope(name),
            this
        );
    }

    /// <summary>
    /// Creates the host scope of a surface.
    /// </summary>
    /// <param name="surface">The name of the surface whose requests the scope counts.</param>
    /// <returns>A new host scope of <paramref name="surface"/>.</returns>
    private HostRateLimitScope CreateScope(string surface) =>
        new(surface, Keyspace, Limits, Logger);
}
