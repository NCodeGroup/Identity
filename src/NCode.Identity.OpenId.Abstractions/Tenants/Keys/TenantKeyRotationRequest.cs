// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// Describes a rotation an operator asks for: the tenant's key to rotate and, optionally, when its successor takes
/// over, when the successor retires and whether the successor rolls over automatically.
/// </summary>
// See ADR-1556.
[PublicAPI]
public sealed class TenantKeyRotationRequest
{
    /// <summary>
    /// Gets the identifier of the tenant that owns the key.
    /// </summary>
    public required string TenantId { get; init; }

    /// <summary>
    /// Gets the identifier of the key to rotate.
    /// </summary>
    public required string SecretId { get; init; }

    /// <summary>
    /// Gets the concurrency token the caller read from the key, or <see langword="null"/> to rotate whatever the tenant
    /// holds. A different stored token answers <see cref="TenantKeyRotationStatuses.Conflict"/>.
    /// </summary>
    public string? ConcurrencyToken { get; init; }

    /// <summary>
    /// Gets the instant the successor starts to sign or encrypt, or <see langword="null"/> for the tenant's activation
    /// delay from now.
    /// </summary>
    public DateTimeOffset? ActivatesWhen { get; init; }

    /// <summary>
    /// Gets a value indicating whether the successor takes over at once, at the server's own instant, as a compromise
    /// answer needs. It names no instant, so no client clock can make it late; it excludes <see cref="ActivatesWhen"/>.
    /// </summary>
    public bool HandOverNow { get; init; }

    /// <summary>
    /// Gets the instant the successor stops signing or encrypting, or <see langword="null"/> for the tenant's key
    /// lifetime after its activation.
    /// </summary>
    public DateTimeOffset? RetiresWhen { get; init; }

    /// <summary>
    /// Gets a value indicating whether the successor rolls over automatically: <see langword="true"/> opts it in,
    /// <see langword="false"/> leaves it without a manager, and <see langword="null"/> gives it the rotated key's
    /// manager.
    /// </summary>
    public bool? AutomaticRollover { get; init; }
}
