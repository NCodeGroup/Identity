// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Contains the names of the second-factor kinds the family ships. The vocabulary is open: a host or a package adds a
/// kind by registering an <see cref="IInteractiveSecondFactor"/> that names it.
/// </summary>
// See ADR-1566.
[PublicAPI]
public static class SecondFactorKinds
{
    /// <summary>
    /// The kind of a passkey.
    /// </summary>
    public const string Passkey = "passkey";

    /// <summary>
    /// The kind of a time-based one-time password.
    /// </summary>
    public const string Totp = "totp";

    /// <summary>
    /// The kind of a one-time code that is mailed to the end user.
    /// </summary>
    public const string EmailCode = "email_code";

    /// <summary>
    /// The kind of a single-use recovery code.
    /// </summary>
    public const string RecoveryCode = "recovery_code";
}
