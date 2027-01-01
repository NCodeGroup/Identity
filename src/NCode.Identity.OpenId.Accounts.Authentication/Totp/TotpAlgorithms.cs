// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Accounts.Authentication.Totp;

/// <summary>
/// Contains the names of the HMAC algorithms RFC 6238 defines a code with, as an <c>otpauth</c> URI writes them.
/// </summary>
// RFC 6238 §1.2 fixes the set.
internal static class TotpAlgorithms
{
    /// <summary>
    /// Contains the name of HMAC-SHA-1, the algorithm every authenticator app implements.
    /// </summary>
    public const string Sha1 = "SHA1";

    /// <summary>
    /// Contains the name of HMAC-SHA-256.
    /// </summary>
    public const string Sha256 = "SHA256";

    /// <summary>
    /// Contains the name of HMAC-SHA-512.
    /// </summary>
    public const string Sha512 = "SHA512";
}
