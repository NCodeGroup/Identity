// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Describes a credential that a registration verified.
/// </summary>
// See ADR-1568.
[PublicAPI]
public sealed class WebAuthnRegisteredCredential
{
    /// <summary>
    /// Gets the credential identifier.
    /// </summary>
    public required ReadOnlyMemory<byte> Id { get; init; }

    /// <summary>
    /// Gets the public key as the COSE_Key that the authenticator gave.
    /// </summary>
    public required ReadOnlyMemory<byte> PublicKey { get; init; }

    /// <summary>
    /// Gets the COSE identifier of the credential's signature algorithm.
    /// </summary>
    public required int Algorithm { get; init; }

    /// <summary>
    /// Gets the signature counter that the authenticator gave.
    /// </summary>
    public required uint SignCount { get; init; }

    /// <summary>
    /// Gets the transports that the authenticator reported.
    /// </summary>
    public required IReadOnlyList<string> Transports { get; init; }

    /// <summary>
    /// Gets a value indicating whether the authenticator verified the user.
    /// </summary>
    public required bool IsUserVerified { get; init; }

    /// <summary>
    /// Gets a value indicating whether the credential is eligible for backup.
    /// </summary>
    public required bool IsBackupEligible { get; init; }

    /// <summary>
    /// Gets a value indicating whether the credential is backed up now.
    /// </summary>
    public required bool IsBackedUp { get; init; }

    /// <summary>
    /// Gets the Authenticator Attestation GUID (AAGUID) of the authenticator.
    /// </summary>
    public required Guid Aaguid { get; init; }
}
