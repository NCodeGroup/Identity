// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of a connection for a reader that lists connections or selects them by their strategy. It
/// has no member for the connection's settings or secrets, so a holder can't mistake it for a connection that owns
/// none.
/// </summary>
// See ADR-1080 and ADR-1563.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class ConnectionSummaryProjection
    : ISupportConnectionStrategy,
        ISupportTenantId,
        ISupportConcurrencyToken
{
    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string TenantId { get; init; }

    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string ConnectionId { get; init; }

    /// <inheritdoc/>
    [MaxLength(MaxLengths.ConcurrencyToken)]
    public required string ConcurrencyToken { get; init; }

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
    /// Gets a value indicating whether the connection is a reserved, system-owned connection that cannot be deleted.
    /// </summary>
    public required bool IsSystem { get; init; }

    /// <summary>
    /// Gets a value indicating whether the connection is enabled.
    /// </summary>
    public required bool IsEnabled { get; init; }

    /// <inheritdoc/>
    public required JsonElement Options { get; init; }
}
