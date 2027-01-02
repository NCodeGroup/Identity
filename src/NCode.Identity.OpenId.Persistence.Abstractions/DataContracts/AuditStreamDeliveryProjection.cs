// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of an audit stream's delivery state for a reader that shows how the stream's deliveries
/// fare. It has no member for the stream's position or lease, which only the delivery uses.
/// </summary>
// See ADR-1080 and ADR-1534.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class AuditStreamDeliveryProjection
{
    /// <summary>
    /// Gets the time at which the stream next attempts a delivery.
    /// </summary>
    public required DateTimeOffset NextAttemptTime { get; init; }

    /// <summary>
    /// Gets the count of deliveries that have failed in a row.
    /// </summary>
    public required int ConsecutiveFailures { get; init; }

    /// <summary>
    /// Gets the time of the last successful delivery, or <see langword="null"/> when there has been none.
    /// </summary>
    public required DateTimeOffset? LastDeliveryTime { get; init; }

    /// <summary>
    /// Gets the time of the last failed delivery, or <see langword="null"/> when there has been none.
    /// </summary>
    public required DateTimeOffset? LastFailureTime { get; init; }

    /// <summary>
    /// Gets a short description of the last failed delivery, or <see langword="null"/> when there has been none.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.AuditStreamError)]
    public required string? LastError { get; init; }
}
