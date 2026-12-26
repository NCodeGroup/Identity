// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.LocalDev.Coordination;

/// <summary>
/// Names the coordination provider that the local stack's hosts share, and builds the settings that bind a host to it.
/// </summary>
/// <remarks>
/// Every host of the stack keeps its coordination state in the one Valkey server through the <c>resp</c> provider, as
/// the replicas of a deployment do, so local development runs the provider a deployment runs. The hosts share one
/// machine name, the default node identity, so each joins its cluster as a node named after its resource.
/// </remarks>
// See ADR-1554.
internal static class LocalCoordination
{
    /// <summary>
    /// The name of the connection string the hosts' coordination provider connects with, <c>coordination</c>.
    /// </summary>
    internal const string ConnectionName = "coordination";

    /// <summary>
    /// The coordination provider every host of the stack is bound to, <c>resp</c>.
    /// </summary>
    internal const string Provider = "resp";

    /// <summary>
    /// Gets the settings, as environment variables, that bind a host to the shared provider as the node it names.
    /// </summary>
    /// <param name="nodeId">The node's identity in its cluster, such as the host's resource name.</param>
    /// <returns>The value of each environment variable, keyed by its name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="nodeId"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="nodeId"/> is empty or white space.</exception>
    internal static IReadOnlyDictionary<string, string> HostSettings(string nodeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        return new Dictionary<string, string>(2, StringComparer.Ordinal)
        {
            ["Coordination__Provider"] = Provider,
            ["Coordination__Host__NodeId"] = nodeId,
        };
    }
}
