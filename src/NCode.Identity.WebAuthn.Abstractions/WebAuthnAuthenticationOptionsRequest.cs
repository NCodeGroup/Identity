// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Describes the request to create the options of a passkey's sign-in.
/// </summary>
// See ADR-1568.
[PublicAPI]
public sealed class WebAuthnAuthenticationOptionsRequest
{
    /// <summary>
    /// Gets the relying party identifier (RP ID).
    /// </summary>
    public required string RelyingPartyId { get; init; }

    /// <summary>
    /// Gets the challenge that the authenticator signs.
    /// </summary>
    public required ReadOnlyMemory<byte> Challenge { get; init; }

    /// <summary>
    /// Gets the credentials that the authenticator may sign in with.
    /// </summary>
    public IReadOnlyList<WebAuthnCredentialDescriptor> AllowCredentials { get; init; } = [];

    /// <summary>
    /// Gets the time that the browser waits for the ceremony.
    /// </summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);
}
