// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Describes the user that a passkey is registered for.
/// </summary>
// See ADR-1568.
[PublicAPI]
public sealed class WebAuthnUser
{
    /// <summary>
    /// Gets the user handle, which is opaque to the authenticator.
    /// </summary>
    public required ReadOnlyMemory<byte> Id { get; init; }

    /// <summary>
    /// Gets the name of the user account.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the name of the user that the authenticator shows.
    /// </summary>
    public required string DisplayName { get; init; }
}
