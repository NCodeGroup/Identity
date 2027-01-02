// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Describes a registered credential as it is stored, which a sign-in is verified against.
/// </summary>
// See ADR-1568.
[PublicAPI]
public sealed class WebAuthnStoredCredential
{
    /// <summary>
    /// Gets the credential identifier.
    /// </summary>
    public required ReadOnlyMemory<byte> Id { get; init; }

    /// <summary>
    /// Gets the public key as the COSE_Key that the registration received.
    /// </summary>
    public required ReadOnlyMemory<byte> PublicKey { get; init; }

    /// <summary>
    /// Gets the signature counter that the last ceremony stored.
    /// </summary>
    public required uint SignCount { get; init; }

    /// <summary>
    /// Gets a value indicating whether the credential is eligible for backup.
    /// </summary>
    public required bool IsBackupEligible { get; init; }
}
