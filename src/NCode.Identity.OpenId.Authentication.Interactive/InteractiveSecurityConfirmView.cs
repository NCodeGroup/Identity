// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The content of the page that confirms the end user before a change of second factors: the password first, and then,
/// for an account that holds an authenticator, a second factor.
/// </summary>
internal sealed record InteractiveSecurityConfirmView
{
    /// <summary>
    /// Gets a value indicating whether the page asks for the password.
    /// </summary>
    public required bool AsksForPassword { get; init; }

    /// <summary>
    /// Gets a value indicating whether the page asks for the code of a second factor the end user was asked for.
    /// </summary>
    public required bool AsksForCode { get; init; }

    /// <summary>
    /// Gets the second factors the end user can choose from, which are empty when there is no choice.
    /// </summary>
    public required IReadOnlyList<InteractiveSecondFactorOption> Kinds { get; init; }

    /// <summary>
    /// Gets the options of the WebAuthn ceremony of the pending second factor, or <see langword="null"/> for a kind that
    /// needs no script.
    /// </summary>
    public string? ScriptOptions { get; init; }
}
