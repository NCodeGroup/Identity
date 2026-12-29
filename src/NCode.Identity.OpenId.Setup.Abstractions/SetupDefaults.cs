// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Setup;

/// <summary>
/// Provides the constants that bound the setup surface.
/// </summary>
[PublicAPI]
public static class SetupDefaults
{
    /// <summary>
    /// The path prefix under which every setup route is mapped.
    /// </summary>
    public const string PathPrefix = "/setup";

    /// <summary>
    /// The minimum length of a configured setup token.
    /// </summary>
    public const int MinimumTokenLength = 32;

    /// <summary>
    /// The minimum length of the root administrator's password.
    /// </summary>
    public const int MinimumRootPasswordLength = 15;

    /// <summary>
    /// The default limit of the setup surface's <c>setup_attempts</c> rate limit: the setup attempts, token checks and
    /// root creations together, allowed per client address each minute, unless
    /// <c>RateLimiting:Limits:setup_attempts</c> sets another.
    /// </summary>
    public const int SetupAttemptsPerMinute = 10;
}
