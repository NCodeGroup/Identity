// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The traits of the sign-in code page that the second-factor kind in use decides.
/// </summary>
internal sealed record InteractiveSignInCodeView
{
    /// <summary>
    /// Gets a value indicating whether the kind sent the code, which the page words as a mailed six-digit code and
    /// offers a resend for; otherwise the page asks for the code the end user holds.
    /// </summary>
    public required bool IsDelivered { get; init; }

    /// <summary>
    /// Gets a value indicating whether the end user can complete the sign-in with another kind, which the page links
    /// the chooser for.
    /// </summary>
    public required bool OffersOtherKinds { get; init; }
}
