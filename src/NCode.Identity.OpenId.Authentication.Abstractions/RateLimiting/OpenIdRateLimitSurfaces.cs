// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Defines the names of the rate-limit surfaces of the OpenID provider, which a <see cref="RateLimitDescriptor"/> names
/// in its <see cref="RateLimitDescriptor.Surfaces"/> to count their requests.
/// </summary>
// See ADR-1246.
[PublicAPI]
public static class OpenIdRateLimitSurfaces
{
    /// <summary>
    /// The OpenID protocol endpoints, whose requests count in their tenant's keyspace.
    /// </summary>
    public const string OpenId = "openid";

    /// <summary>
    /// The interactive sign-in and consent surface, whose requests count in their tenant's keyspace, together with the
    /// protocol endpoints' under the per-minute address and tenant limits.
    /// </summary>
    public const string InteractiveAuthentication = "interactive-authentication";
}
