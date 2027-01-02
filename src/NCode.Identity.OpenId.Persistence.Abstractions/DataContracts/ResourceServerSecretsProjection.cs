// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using NCode.Identity.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of the secrets that a resource server owns for a reader that shows their metadata.
/// </summary>
// See ADR-1080.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class ResourceServerSecretsProjection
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

    /// <summary>
    /// Gets the concurrency token of the resource server's collection of secrets, which every change to one of them
    /// bumps.
    /// </summary>
    [MaxLength(MaxLengths.ConcurrencyToken)]
    public required string ConcurrencyToken { get; init; }

    /// <summary>
    /// Gets the metadata of the secrets, the oldest first.
    /// </summary>
    public required IReadOnlyList<SecretMetadataProjection> Secrets { get; init; }
}
