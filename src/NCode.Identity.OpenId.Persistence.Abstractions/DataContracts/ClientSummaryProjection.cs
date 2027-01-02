// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of a client for a reader that lists clients. It has no member for the client's settings
/// or secrets, so a holder can't mistake it for a client that owns none.
/// </summary>
// See ADR-1080.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class ClientSummaryProjection
    : ISupportTenantId,
        ISupportClientId,
        ISupportConcurrencyToken
{
    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string TenantId { get; init; }

    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string ClientId { get; init; }

    /// <inheritdoc/>
    [MaxLength(MaxLengths.ConcurrencyToken)]
    public required string ConcurrencyToken { get; init; }

    /// <summary>
    /// Gets a value indicating whether the client is disabled.
    /// </summary>
    public required bool IsDisabled { get; init; }

    /// <summary>
    /// Gets the identifier of the client's principal.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.PrincipalId)]
    public required string PrincipalId { get; init; }

    /// <summary>
    /// Gets the type of the node that owns this client as its machine client, <c>platform</c> or <c>team</c>, or
    /// <c>null</c> for an ordinary client.
    /// </summary>
    [MaxLength(MaxLengths.ResourceType)]
    public required string? OwningNodeType { get; init; }

    /// <summary>
    /// Gets the identifier of the node that owns this client: the team's identifier, or <c>platform</c>; <c>null</c>
    /// for an ordinary client.
    /// </summary>
    [MaxLength(MaxLengths.ResourceId)]
    public required string? OwningNodeId { get; init; }

    /// <summary>
    /// Gets the identifier of the resource server this client acts for, or <c>null</c> for an ordinary client.
    /// </summary>
    [MaxLength(MaxLengths.ResourceId)]
    public required string? ResourceServerId { get; init; }
}
