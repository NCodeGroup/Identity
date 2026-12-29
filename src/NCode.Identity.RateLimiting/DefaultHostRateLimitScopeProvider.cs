// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Coordination;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides the default implementation of <see cref="IHostRateLimitScopeProvider"/>: the host scope of a surface counts
/// in the keyspace <see cref="CoordinationHostOptions"/> names followed by the segment <see cref="KeyspaceSegment"/>,
/// with the limits <see cref="RateLimitingOptions"/> sets.
/// </summary>
/// <param name="hostOptions">The host's coordination options, which name its keyspace.</param>
/// <param name="options">The rate-limiting options, which set the host's limits.</param>
/// <param name="logger">The logger each scope logs a refusal with.</param>
// See ADR-1246.
internal sealed class DefaultHostRateLimitScopeProvider(
    IOptions<CoordinationHostOptions> hostOptions,
    IOptions<RateLimitingOptions> options,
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
    private IReadOnlyDictionary<string, int> Limits { get; } =
        options.Value.Limits.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Gets the logger each scope logs a refusal with.
    /// </summary>
    private ILogger Logger { get; } = logger;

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

        return new HostRateLimitScope(surface, Keyspace, Limits, Logger);
    }
}
