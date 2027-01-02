// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Describes the request to create the options of a passkey's registration.
/// </summary>
// See ADR-1568.
[PublicAPI]
public sealed class WebAuthnRegistrationOptionsRequest
{
    /// <summary>
    /// Gets the relying party.
    /// </summary>
    public required WebAuthnRelyingParty RelyingParty { get; init; }

    /// <summary>
    /// Gets the user that the passkey is registered for.
    /// </summary>
    public required WebAuthnUser User { get; init; }

    /// <summary>
    /// Gets the challenge that the authenticator signs.
    /// </summary>
    public required ReadOnlyMemory<byte> Challenge { get; init; }

    /// <summary>
    /// Gets the credentials that are registered already, which the authenticator must not register again.
    /// </summary>
    public IReadOnlyList<WebAuthnCredentialDescriptor> ExcludeCredentials { get; init; } = [];

    /// <summary>
    /// Gets the time that the browser waits for the ceremony.
    /// </summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);
}
