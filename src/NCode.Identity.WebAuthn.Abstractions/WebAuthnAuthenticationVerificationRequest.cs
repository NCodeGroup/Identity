// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Describes the request to verify the response of a passkey's sign-in.
/// </summary>
// See ADR-1568.
[PublicAPI]
public sealed class WebAuthnAuthenticationVerificationRequest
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
    /// Gets the <c>AuthenticationResponseJSON</c> that the browser gave.
    /// </summary>
    public required string Response { get; init; }

    /// <summary>
    /// Gets the user handle, which is the <c>id</c> of the account's user.
    /// </summary>
    public required ReadOnlyMemory<byte> UserHandle { get; init; }

    /// <summary>
    /// Gets the credentials of the account that the response may be signed with.
    /// </summary>
    public required IReadOnlyList<WebAuthnStoredCredential> AllowedCredentials { get; init; }
}
