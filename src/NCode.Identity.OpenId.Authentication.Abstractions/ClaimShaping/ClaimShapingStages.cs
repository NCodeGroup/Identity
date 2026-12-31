// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Provides the names of the stages at which claim shapers run.
/// </summary>
// See ADR-1570.
[PublicAPI]
public static class ClaimShapingStages
{
    /// <summary>
    /// The stage that shapes the claims of an access token.
    /// </summary>
    public const string AccessToken = "access_token";

    /// <summary>
    /// The stage that shapes the claims of an ID token.
    /// </summary>
    public const string IdToken = "id_token";

    /// <summary>
    /// The stage that shapes the claims of the UserInfo response.
    /// </summary>
    public const string UserInfo = "user_info";
}
