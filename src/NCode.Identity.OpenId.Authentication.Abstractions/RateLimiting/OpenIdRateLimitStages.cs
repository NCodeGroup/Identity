// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Defines the names of the rate-limit stages that the OpenID protocol endpoints judge once a confidential client has
/// authenticated, besides the <see cref="RateLimitStages"/> every surface shares.
/// </summary>
// See ADR-1246.
[PublicAPI]
public static class OpenIdRateLimitStages
{
    /// <summary>
    /// A request from a confidential client, judged once the client has authenticated.
    /// </summary>
    public const string ClientAuthentication = "client_authentication";

    /// <summary>
    /// A token request from a confidential client, judged once the client has authenticated.
    /// </summary>
    public const string TokenRequest = "token_request";
}
