// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.RateLimiting.Options;

/// <summary>
/// Contains the options of the host scope, which counts the requests of every surface that serves no tenant: the limit
/// of each rate-limit descriptor the host sets in place of the descriptor's default limit.
/// </summary>
// See ADR-1246 and ADR-1137.
[PublicAPI]
public sealed class RateLimitingOptions
{
    /// <summary>
    /// Gets the name of the configuration section that binds these options.
    /// </summary>
    public const string SectionName = "RateLimiting";

    /// <summary>
    /// Gets or sets the limit of each rate-limit descriptor the host scope judges, by the descriptor's name, such as
    /// <c>RateLimiting:Limits:api_address</c>: the most requests the descriptor admits in one window. A descriptor
    /// without one is limited by its default limit. Each name is a registered descriptor's, and each limit is at least
    /// one.
    /// </summary>
    public Dictionary<string, int> Limits { get; set; } = new(StringComparer.Ordinal);
}
