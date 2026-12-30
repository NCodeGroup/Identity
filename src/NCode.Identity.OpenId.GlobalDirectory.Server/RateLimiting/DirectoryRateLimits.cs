// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.GlobalDirectory.Server.RateLimiting;

/// <summary>
/// Defines the names of the directory API's rate-limit surface and of its rate limits, which an operator names in
/// <c>RateLimiting:Limits</c> to set a limit.
/// </summary>
// See ADR-1246.
internal static class DirectoryRateLimits
{
    /// <summary>
    /// The name of the directory API's rate-limit surface.
    /// </summary>
    public const string Surface = "directory";

    /// <summary>
    /// The name of the per-minute limit of the requests from one remote address, judged before the caller is
    /// authenticated, the token route's included.
    /// </summary>
    public const string Address = "directory_address";

    /// <summary>
    /// The name of the per-minute limit of the requests of one authenticated client, a cell, judged once its bearer
    /// access token is validated.
    /// </summary>
    public const string Client = "directory_client";
}
