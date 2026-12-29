// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Management.Contracts.Secrets;

/// <summary>
/// Represents the request body to rotate a tenant's key on demand: the server generates a successor like the rotated
/// key, which takes over at the hand-over instant, and the rotated key retires at that instant.
/// </summary>
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class RotateTenantKeyRequest
{
    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> when the successor takes over, or <see langword="null"/> to hand over
    /// after the tenant's key activation delay. Never before the rotation, though an instant within the tenant's clock
    /// skew before the server's is taken as now.
    /// </summary>
    public DateTimeOffset? ActivatesWhen { get; init; }

    /// <summary>
    /// Gets a value indicating whether the successor takes over at once, at the server's instant, as a compromise
    /// answer needs; it excludes <see cref="ActivatesWhen"/>.
    /// </summary>
    public bool HandOverNow { get; init; }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> when the successor stops signing or encrypting, or <see langword="null"/>
    /// to retire it after the tenant's key lifetime from the hand-over. Always after <see cref="ActivatesWhen"/>.
    /// </summary>
    public DateTimeOffset? RetiresWhen { get; init; }

    /// <summary>
    /// Gets a value indicating whether the successor rolls over as itself, or <see langword="null"/> to keep the
    /// rotated key's choice. <see langword="true"/> opts the successor in; <see langword="false"/> leaves it to the
    /// operator.
    /// </summary>
    public bool? AutomaticRollover { get; init; }
}
