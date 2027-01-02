// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Describes the outcome of the verification of a passkey's sign-in: the credential is verified, or it is refused with
/// an error code.
/// </summary>
// See ADR-1568.
[PublicAPI]
public sealed class WebAuthnAuthenticationResult
{
    /// <summary>
    /// Creates the result for a sign-in that is verified.
    /// </summary>
    /// <param name="credential">The credential that the sign-in verified.</param>
    /// <returns>The <see cref="WebAuthnAuthenticationResult"/> that carries the credential.</returns>
    public static WebAuthnAuthenticationResult Verified(WebAuthnAssertedCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        return new WebAuthnAuthenticationResult(credential, null);
    }

    /// <summary>
    /// Creates the result for a sign-in that is refused.
    /// </summary>
    /// <param name="error">The code that names the reason, one of the <see cref="WebAuthnErrors"/>.</param>
    /// <returns>The <see cref="WebAuthnAuthenticationResult"/> that is refused with the error code.</returns>
    public static WebAuthnAuthenticationResult Refused(string error)
    {
        ArgumentException.ThrowIfNullOrEmpty(error);
        return new WebAuthnAuthenticationResult(null, error);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="WebAuthnAuthenticationResult"/> class.
    /// </summary>
    /// <param name="credential">The verified credential, or <see langword="null"/> when it is refused.</param>
    /// <param name="error">The code that names the reason, or <see langword="null"/> when it is verified.</param>
    private WebAuthnAuthenticationResult(WebAuthnAssertedCredential? credential, string? error)
    {
        Credential = credential;
        Error = error;
    }

    /// <summary>
    /// Gets the credential that the sign-in verified, or <see langword="null"/> when it is refused.
    /// </summary>
    public WebAuthnAssertedCredential? Credential { get; }

    /// <summary>
    /// Gets the code that names the reason the sign-in is refused, or <see langword="null"/> when it is verified.
    /// </summary>
    public string? Error { get; }

    /// <summary>
    /// Gets a value indicating whether the sign-in is verified.
    /// </summary>
    [MemberNotNullWhen(true, nameof(Credential))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsVerified => Error is null;
}
