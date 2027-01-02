// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of an audit stream for a reader that shows the stream, with the metadata of its signing
/// secrets and the progress of its deliveries. It has no member for a signing secret's protected value, so its query
/// reads none.
/// </summary>
// A delivery changes the projection but not its concurrency token, so the projection doesn't implement
// ISupportConcurrencyToken, whose token stands for the whole answer of a GET. See ADR-1080 and ADR-1534.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class AuditStreamSummaryProjection : ISupportTenantId
{
    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string TenantId { get; init; }

    /// <summary>
    /// Gets the identifier of the stream, unique within its tenant.
    /// </summary>
    [MaxLength(MaxLengths.ResourceId)]
    public required string StreamId { get; init; }

    /// <summary>
    /// Gets the concurrency token of the stream, which an update checks and a delivery leaves as it is.
    /// </summary>
    [MaxLength(MaxLengths.ConcurrencyToken)]
    public required string ConcurrencyToken { get; init; }

    /// <summary>
    /// Gets the human-readable name of the stream.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.DisplayName)]
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets the URL that receives the deliveries.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.UrlValue)]
    public required string Endpoint { get; init; }

    /// <summary>
    /// Gets a value indicating whether the stream delivers.
    /// </summary>
    public required bool IsEnabled { get; init; }

    /// <summary>
    /// Gets the time at which the stream was created.
    /// </summary>
    public required DateTimeOffset CreatedTime { get; init; }

    /// <summary>
    /// Gets the metadata of the secrets that sign the stream's deliveries, the oldest first.
    /// </summary>
    public required IReadOnlyList<AuditStreamSigningSecretProjection> SigningSecrets { get; init; }

    /// <summary>
    /// Gets the progress of the stream's deliveries, or <see langword="null"/> on a stream that is not yet stored.
    /// </summary>
    public required AuditStreamDeliveryProjection? Delivery { get; init; }
}
