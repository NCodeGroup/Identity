// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Contains the error codes the second-factor seam reports. The vocabulary is open: a kind reports a code of its own.
/// </summary>
// See ADR-1566.
[PublicAPI]
public static class InteractiveSecondFactorErrors
{
    /// <summary>
    /// The end user has presented too many wrong responses for the factor.
    /// </summary>
    public const string TooManyAttempts = "too_many_attempts";

    /// <summary>
    /// The kind cannot challenge the end user, such as when it holds no credential for the account.
    /// </summary>
    public const string Unavailable = "second_factor_unavailable";
}
