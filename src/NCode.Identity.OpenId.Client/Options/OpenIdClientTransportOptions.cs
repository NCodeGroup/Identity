// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Client.Options;

/// <summary>
/// Bounds the calls of the <c>upstream</c> transport, which a tenant's connection uses to reach its provider.
/// </summary>
// See ADR-1563.
[PublicAPI]
public sealed class OpenIdClientTransportOptions
{
    /// <summary>
    /// Gets or sets how long a cached document is served before it is refreshed.
    /// The default is 15 minutes.
    /// </summary>
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Gets or sets how long a cached document may be served at most since it was fetched. The default is one hour.
    /// </summary>
    public TimeSpan StaleLifetime { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Gets or sets the minimum time between two refreshes for an unknown <c>kid</c>. The default is five minutes.
    /// </summary>
    public TimeSpan MinimumRefreshInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets or sets how long a failed fetch is remembered. The default is one
    /// minute.
    /// </summary>
    public TimeSpan FailureLifetime { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Gets or sets the time one attempt may take. The default is ten seconds.
    /// </summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets or sets the time a whole call may take. The default is 15 seconds.
    /// </summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Gets or sets the maximum size, in bytes, of a response body. The default is
    /// 524288 (512 KiB).
    /// </summary>
    public int MaxResponseSizeBytes { get; set; } = 524288;
}
