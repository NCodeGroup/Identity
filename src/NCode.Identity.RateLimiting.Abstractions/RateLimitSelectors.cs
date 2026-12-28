// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides the partition value selectors that every surface shares.
/// </summary>
// See ADR-1246.
[PublicAPI]
public static class RateLimitSelectors
{
    /// <summary>
    /// Gets the selector that counts a request by its remote address: an IPv4 address as itself, an IPv4-mapped IPv6
    /// address as the IPv4 address it maps, and any other IPv6 address by its <c>/64</c>. A request without a remote
    /// address is not counted.
    /// </summary>
    public static Func<RateLimitContext, string?> RemoteAddress { get; } =
        static context =>
            context.HttpContext.Connection.RemoteIpAddress is { } address
                ? RemoteAddressPartition.GetValue(address)
                : null;
}
