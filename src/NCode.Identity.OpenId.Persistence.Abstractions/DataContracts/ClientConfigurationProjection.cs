// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of a client's configuration for a reader that copies clients without their credentials.
/// It has no member for the client's secrets, so a holder can't mistake it for a client that owns none.
/// </summary>
// See ADR-1080.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class ClientConfigurationProjection : ISupportClientId
{
    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string ClientId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the client is disabled.
    /// </summary>
    public required bool IsDisabled { get; init; }

    /// <summary>
    /// Gets the type of the node that owns this client as its machine client, <c>platform</c> or <c>team</c>, or
    /// <c>null</c> for an ordinary client.
    /// </summary>
    [MaxLength(MaxLengths.ResourceType)]
    public required string? OwningNodeType { get; init; }

    /// <summary>
    /// Gets the identifier of the resource server this client acts for, or <c>null</c> for an ordinary client.
    /// </summary>
    [MaxLength(MaxLengths.ResourceId)]
    public required string? ResourceServerId { get; init; }

    /// <summary>
    /// Gets the client's own settings document: a JSON object, which is empty when the client has no settings.
    /// </summary>
    public required JsonElement Settings { get; init; }
}
