// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of a resource server for a reader that lists resource servers. It has no member for the
/// resource server's settings or secrets, so a holder can't mistake it for a resource server that owns none.
/// </summary>
// See ADR-1080.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class ResourceServerSummaryProjection
    : ISupportTenantId,
        ISupportResourceServerId,
        ISupportConcurrencyToken
{
    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string TenantId { get; init; }

    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string ResourceServerId { get; init; }

    /// <inheritdoc/>
    [MaxLength(MaxLengths.ConcurrencyToken)]
    public required string ConcurrencyToken { get; init; }

    /// <summary>
    /// Gets the operator-supplied audience identifier for this resource server.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.ResourceServerIdentifier)]
    public required string Identifier { get; init; }

    /// <summary>
    /// Gets the human-readable name for this resource server.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.DisplayName)]
    public required string Name { get; init; }

    /// <summary>
    /// Gets a value indicating whether this resource server is a reserved, system-owned resource server that cannot be
    /// deleted.
    /// </summary>
    public required bool IsSystem { get; init; }

    /// <summary>
    /// Gets a value indicating whether this resource server is disabled.
    /// </summary>
    public required bool IsDisabled { get; init; }

    /// <summary>
    /// Gets the scopes owned by this resource server.
    /// </summary>
    public required IReadOnlyCollection<PersistedScope> Scopes { get; init; }
}
