// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Management.Endpoints;

namespace NCode.Identity.OpenId.Management.RateLimiting;

/// <summary>
/// Defines the names of the management API's rate-limit surface and of its rate limits, which an operator names in
/// <c>RateLimiting:Limits</c> to set a limit.
/// </summary>
// See ADR-1246.
internal static class ManagementRateLimits
{
    /// <summary>
    /// The name of the management API's rate-limit surface, the name of its root endpoint group.
    /// </summary>
    public const string Surface = ManagementEndpointGroups.Root;

    /// <summary>
    /// The name of the per-minute limit of the requests from one remote address, judged before the caller is
    /// authenticated.
    /// </summary>
    public const string Address = "api_address";

    /// <summary>
    /// The name of the per-minute limit of the requests of one authenticated management caller, judged once its access
    /// token is validated.
    /// </summary>
    public const string Principal = "api_principal";

    /// <summary>
    /// The limit of <see cref="Address"/> when the host sets none: 1,200 requests a minute, 20 a second.
    /// </summary>
    public const int DefaultAddressLimit = 1200;

    /// <summary>
    /// The limit of <see cref="Principal"/> when the host sets none: 600 requests a minute, 10 a second.
    /// </summary>
    public const int DefaultPrincipalLimit = 600;
}
