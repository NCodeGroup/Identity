// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.Events.Audit;

namespace NCode.Identity.OpenId.Management.Auditing;

/// <summary>
/// An audit event raised when an administrator adds, generates, rotates, updates, or deletes a secret belonging to a
/// connection. The owning connection is carried by <see cref="ConnectionId"/>, the owning tenant by
/// <see cref="IAuditEvent.TenantId"/>, and the secret's identifier by
/// <see cref="IResourceChangeAuditEvent.ResourceId"/>; the event never carries secret material.
/// </summary>
[PublicAPI]
public sealed record ConnectionSecretChangedAuditEvent : ResourceChangeAuditEvent
{
    /// <summary>
    /// Gets the identifier of the connection the secret belongs to.
    /// </summary>
    public required string ConnectionId { get; init; }

    /// <inheritdoc />
    public override string ResourceType => ManagementResourceTypes.ConnectionSecret;

    /// <inheritdoc />
    /// <remarks>
    /// Lists the owning connection.
    /// </remarks>
    protected override IEnumerable<AuditResource> ParentResources =>
        [new AuditResource(ManagementResourceTypes.Connection, ConnectionId)];
}
