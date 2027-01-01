// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of a connection for the paths that sign end users in and validate their subjects. It has
/// no member for the connection's secrets, so a holder can't mistake it for a connection that owns none; a strategy
/// reads the credentials of a connection at the moment it uses them.
/// </summary>
// See ADR-1080 and ADR-1563.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class ConnectionSignInProjection : ISupportConnectionStrategy, ISupportTenantId
{
    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string TenantId { get; init; }

    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string ConnectionId { get; init; }

    /// <inheritdoc/>
    [MaxLength(OpenIdMaxLengths.ConnectionName)]
    public required string Name { get; init; }

    /// <inheritdoc/>
    [MaxLength(OpenIdMaxLengths.ConnectionStrategy)]
    public required string Strategy { get; init; }

    /// <summary>
    /// Gets the name that the sign-in picker shows for the connection.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.DisplayName)]
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets a value indicating whether the connection is enabled.
    /// </summary>
    public required bool IsEnabled { get; init; }

    /// <inheritdoc/>
    public required JsonElement Options { get; init; }

    /// <summary>
    /// Gets the connection's own settings document: a JSON object, which is empty when the connection has no settings.
    /// </summary>
    public required JsonElement Settings { get; init; }
}
