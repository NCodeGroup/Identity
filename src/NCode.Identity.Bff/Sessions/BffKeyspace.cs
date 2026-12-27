// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;

namespace NCode.Identity.Bff.Sessions;

/// <summary>
/// Builds the keyspace of the BFF's coordination state: the host's keyspace followed by the segment <c>bff</c>, which
/// holds the session store's records, the refresh leases and fences, and the retirement leases.
/// </summary>
internal static class BffKeyspace
{
    /// <summary>
    /// The segment that follows the host's keyspace segments.
    /// </summary>
    public const string Segment = "bff";

    /// <summary>
    /// Creates the keyspace of the BFF from the host's coordination options.
    /// </summary>
    /// <param name="options">The host's coordination options.</param>
    /// <returns>The host's cluster and keyspace segments, followed by <see cref="Segment"/>.</returns>
    public static Keyspace Create(CoordinationHostOptions options) =>
        new(options.Cluster, [.. options.KeyspaceSegments, Segment]);
}
