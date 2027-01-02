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
    /// The kind cannot challenge the end user or judge the response, such as when it holds no credential for the
    /// account, or when other requests kept changing the credential while it judged.
    /// </summary>
    public const string Unavailable = "second_factor_unavailable";

    /// <summary>
    /// The code the end user presented is wrong, has expired or was accepted before.
    /// </summary>
    public const string InvalidCode = "invalid_code";

    /// <summary>
    /// The name for a credential is missing or too long.
    /// </summary>
    public const string InvalidName = "invalid_name";

    /// <summary>
    /// The pending enrollment ended: it expired, was confirmed or took too many wrong codes, or another session began
    /// it.
    /// </summary>
    public const string EnrollmentEnded = "enrollment_ended";

    /// <summary>
    /// The account holds as many credentials of the kind as it can.
    /// </summary>
    public const string TooManyCredentials = "too_many_credentials";

    /// <summary>
    /// The passkey's response was refused: it didn't verify, or it answered another challenge, origin or relying party.
    /// </summary>
    public const string InvalidPasskey = "invalid_passkey";

    /// <summary>
    /// The passkey's signature counter didn't advance, which can be the sign of a cloned key.
    /// </summary>
    // See ADR-1568 decision 12.
    public const string SignatureCounterNotAdvanced = "signature_counter_not_advanced";
}
