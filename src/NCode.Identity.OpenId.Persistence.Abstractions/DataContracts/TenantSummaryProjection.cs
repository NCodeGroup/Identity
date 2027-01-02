// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of a tenant for a reader that lists tenants. It has no member for the tenant's secrets,
/// so a holder can't mistake it for a tenant that owns none.
/// </summary>
// See ADR-1080.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class TenantSummaryProjection
    : ISupportTenantId,
        ISupportTeamId,
        ISupportConcurrencyToken
{
    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string TenantId { get; init; }

    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string TeamId { get; init; }

    /// <inheritdoc/>
    [MaxLength(MaxLengths.ConcurrencyToken)]
    public required string ConcurrencyToken { get; init; }

    /// <summary>
    /// Gets the issuer identifier of the tenant, or <c>null</c> for a tenant that no strategy serves.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.Issuer)]
    public required string? Issuer { get; init; }

    /// <summary>
    /// Gets the mutual-TLS endpoint-alias authority of the tenant (RFC 8705 §5), or <c>null</c> when the tenant
    /// publishes no aliases.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.Issuer)]
    public required string? MtlsEndpointAliasAuthority { get; init; }

    /// <summary>
    /// Gets a value indicating whether the tenant is disabled.
    /// </summary>
    public required bool IsDisabled { get; init; }

    /// <summary>
    /// Gets the display name of the tenant.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets the tenant's own settings document: a JSON object, from which a list resolves the tenant's effective
    /// environment.
    /// </summary>
    public required JsonElement Settings { get; init; }
}
