// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Describes a credential that a sign-in verified.
/// </summary>
// See ADR-1568.
[PublicAPI]
public sealed class WebAuthnAssertedCredential
{
    /// <summary>
    /// Gets the credential identifier.
    /// </summary>
    public required ReadOnlyMemory<byte> Id { get; init; }

    /// <summary>
    /// Gets the signature counter that the authenticator gave, which replaces the stored one.
    /// </summary>
    public required uint SignCount { get; init; }

    /// <summary>
    /// Gets a value indicating whether the authenticator verified the user.
    /// </summary>
    public required bool IsUserVerified { get; init; }

    /// <summary>
    /// Gets a value indicating whether the credential is backed up now.
    /// </summary>
    public required bool IsBackedUp { get; init; }
}
