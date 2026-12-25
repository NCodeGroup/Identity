// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Coordination;

namespace NCode.Identity.OpenId.Coordination;

/// <summary>
/// Provides the coordination keys of the change notification topics: the host's keyspace, which
/// <see cref="CoordinationHostOptions"/> names, followed by <c>change-notification</c> and the name of the topic. Every
/// node of a cluster derives the same key for a topic, so a notification that one node publishes reaches them all.
/// </summary>
// See ADR-1205.
internal sealed class ChangeNotificationTopics(IOptions<CoordinationHostOptions> hostOptions)
{
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;

    /// <summary>
    /// Gets the coordination key of a topic.
    /// </summary>
    /// <param name="topic">The name of the topic.</param>
    /// <returns>The key that the topic's notifications are published and subscribed on.</returns>
    public CoordinationKey ForTopic(string topic)
    {
        var options = HostOptions.Value;
        var keyspace = new Keyspace(options.Cluster, [.. options.KeyspaceSegments]);
        return keyspace.CreateKey("change-notification", topic);
    }
}
