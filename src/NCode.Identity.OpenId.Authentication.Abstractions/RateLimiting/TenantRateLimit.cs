// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.RateLimiting;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Describes how a tenant sets and meters a <see cref="RateLimitDescriptor"/> of the OpenID provider's surfaces: the
/// settings that hold its limit and overage, and the usage meters an admitted request records. A package contributes
/// one through <c>ICollectionDataSource&lt;TenantRateLimit&gt;</c> for each descriptor whose limit a tenant sets; a
/// descriptor without one takes its <see cref="RateLimitDescriptor.DefaultLimit"/>.
/// </summary>
// See ADR-1246, ADR-1198 and ADR-1199.
[PublicAPI]
public sealed class TenantRateLimit
{
    /// <summary>
    /// Gets the <see cref="RateLimitDescriptor.Name"/> of the descriptor whose limit the tenant sets.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the key of the setting that holds the most requests the limit admits in one window. A limit is read from
    /// the client's effective settings when the stage names a client, and from the tenant's otherwise; a tenant or
    /// client that does not set it is not limited.
    /// </summary>
    public required SettingKey<int> LimitKey { get; init; }

    /// <summary>
    /// Gets the key of the setting that holds the most requests admitted past <see cref="LimitKey"/> in one window as
    /// billable overage, or <see langword="null"/> when the limit refuses at its limit. The descriptor's window must be
    /// fixed.
    /// </summary>
    public SettingKey<int>? OverageKey { get; init; }

    /// <summary>
    /// Gets the usage meter recorded for every request that the stage and every later stage admit, or
    /// <see langword="null"/> when the limit records none.
    /// </summary>
    public string? UsageMeter { get; init; }

    /// <summary>
    /// Gets the usage meter recorded in addition to <see cref="UsageMeter"/> for a request admitted past the limit as
    /// overage, or <see langword="null"/> when the limit records none. It requires an <see cref="OverageKey"/>.
    /// </summary>
    public string? OverageUsageMeter { get; init; }
}
