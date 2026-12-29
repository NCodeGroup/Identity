// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Setup.RateLimiting;

/// <summary>
/// Defines the names of the setup surface's rate-limit surface and of its rate limit, which an operator names in
/// <c>RateLimiting:Limits</c> to set the limit.
/// </summary>
// See ADR-1246 and ADR-1512.
internal static class SetupRateLimits
{
    /// <summary>
    /// The name of the setup surface's rate-limit surface, the name of its endpoint group.
    /// </summary>
    public const string Surface = SetupEndpointGroup.GroupName;

    /// <summary>
    /// The name of the per-minute limit of the setup attempts from one remote address, token checks and root creations
    /// together.
    /// </summary>
    public const string Attempts = "setup_attempts";
}
