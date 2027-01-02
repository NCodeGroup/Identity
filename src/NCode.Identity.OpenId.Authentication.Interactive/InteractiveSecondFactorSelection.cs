// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The second factors a password check offers an account, or whether the account enrolls one during the sign-in.
/// </summary>
/// <param name="Factors">The factors the end user chooses from, which are empty when the password completes the
/// sign-in, or <see langword="null"/> when the connection requires a second factor that the account cannot
/// complete.</param>
/// <param name="RequiresEnrollment">Whether the connection requires a second factor and the account holds no
/// authenticator, so the end user enrolls a kind during the sign-in.</param>
// See ADR-1566 decision 8.
internal readonly record struct InteractiveSecondFactorSelection(
    IReadOnlyList<IInteractiveSecondFactor>? Factors,
    bool RequiresEnrollment
);
