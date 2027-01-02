// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Provides the two WebAuthn ceremonies: each creates the options that the browser passes to the authenticator and
/// verifies the response that the browser gives back. It knows no tenant, account or OpenID type.
/// </summary>
// See ADR-1568.
[PublicAPI]
public interface IWebAuthnCeremonies
{
    /// <summary>
    /// Creates the <c>PublicKeyCredentialCreationOptionsJSON</c> of a passkey's registration.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The options as JSON.</returns>
    string CreateRegistrationOptions(WebAuthnRegistrationOptionsRequest request);

    /// <summary>
    /// Verifies the response of a passkey's registration.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The credential when the response is verified; otherwise, the error code that refuses it.</returns>
    WebAuthnRegistrationResult VerifyRegistration(WebAuthnRegistrationVerificationRequest request);

    /// <summary>
    /// Creates the <c>PublicKeyCredentialRequestOptionsJSON</c> of a passkey's sign-in.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The options as JSON.</returns>
    string CreateAuthenticationOptions(WebAuthnAuthenticationOptionsRequest request);

    /// <summary>
    /// Verifies the response of a passkey's sign-in.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The credential when the response is verified; otherwise, the error code that refuses it.</returns>
    WebAuthnAuthenticationResult VerifyAuthentication(
        WebAuthnAuthenticationVerificationRequest request
    );
}
