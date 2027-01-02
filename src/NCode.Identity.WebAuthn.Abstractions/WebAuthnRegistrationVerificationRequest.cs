// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Describes the request to verify the response of a passkey's registration.
/// </summary>
// See ADR-1568.
[PublicAPI]
public sealed class WebAuthnRegistrationVerificationRequest
{
    /// <summary>
    /// Gets the relying party.
    /// </summary>
    public required WebAuthnRelyingParty RelyingParty { get; init; }

    /// <summary>
    /// Gets the challenge that the options carried.
    /// </summary>
    public required ReadOnlyMemory<byte> Challenge { get; init; }

    /// <summary>
    /// Gets the <c>RegistrationResponseJSON</c> that the browser gave.
    /// </summary>
    public required string Response { get; init; }
}
