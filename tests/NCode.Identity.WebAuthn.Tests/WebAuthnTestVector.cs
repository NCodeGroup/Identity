// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.WebAuthn.Tests;

/// <summary>
/// One registration and one authentication of a credential, each value a hexadecimal byte string.
/// </summary>
internal sealed record WebAuthnTestVector(
    string RegistrationChallenge,
    string CredentialId,
    string RegistrationClientDataJson,
    string AttestationObject,
    string AuthenticationChallenge,
    string AuthenticationClientDataJson,
    string AuthenticatorData,
    string Signature
);
