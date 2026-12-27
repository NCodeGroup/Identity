// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;

namespace NCode.Identity.OpenId.LocalDev.Coordination;

/// <summary>
/// Binds a host of the local stack to the coordination provider that the stack's hosts share.
/// </summary>
internal static class CoordinationRegistration
{
    extension(IResourceBuilder<ProjectResource> project)
    {
        /// <summary>
        /// Hands the host the Valkey server's connection string as <c>ConnectionStrings:coordination</c>, binds its
        /// coordination to the <c>resp</c> provider as the node <paramref name="nodeId"/>, and holds its start until
        /// the server runs.
        /// </summary>
        /// <param name="valkey">The Valkey server the stack's hosts share.</param>
        /// <param name="nodeId">The node's identity in its cluster, such as the host's resource name.</param>
        /// <returns>The same resource builder, to chain further calls.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="valkey"/> or <paramref name="nodeId"/> is
        /// <c>null</c>.</exception>
        /// <exception cref="ArgumentException"><paramref name="nodeId"/> is empty or white space.</exception>
        [ExcludeFromCodeCoverage(Justification = "Aspire resource wiring.")]
        internal IResourceBuilder<ProjectResource> WithCoordination(
            IResourceBuilder<ValkeyResource> valkey,
            string nodeId
        )
        {
            ArgumentNullException.ThrowIfNull(project);
            ArgumentNullException.ThrowIfNull(valkey);

            var settings = LocalCoordination.HostSettings(nodeId);
            project.WithReference(valkey, LocalCoordination.ConnectionName);
            foreach (var (name, value) in settings)
            {
                project.WithEnvironment(name, value);
            }

            return project.WaitFor(valkey);
        }
    }
}
