// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace NCode.Identity.OpenId.Accounts.Authentication.Passkeys;

/// <summary>
/// Represents the data a passkey credential is stored with: its WebAuthn credential identifier, its public key, the
/// relying party it is bound to and the state its authenticator reported.
/// </summary>
// See ADR-1568.
internal sealed record PasskeyCredentialData
{
    /// <summary>
    /// Gets the WebAuthn credential identifier, encoded as base64url.
    /// </summary>
    public required string CredentialId { get; init; }

    /// <summary>
    /// Gets the credential's public key, encoded as base64url.
    /// </summary>
    public required string PublicKey { get; init; }

    /// <summary>
    /// Gets the identifier of the relying party the credential is bound to.
    /// </summary>
    public required string RelyingPartyId { get; init; }

    /// <summary>
    /// Gets the signature counter the authenticator reported last.
    /// </summary>
    public required uint SignCount { get; init; }

    /// <summary>
    /// Gets the transports the authenticator reported.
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
    /// Gets a value indicating whether the credential is backed up.
    /// </summary>
    public required bool IsBackedUp { get; init; }

    /// <summary>
    /// Gets the authenticator attestation GUID.
    /// </summary>
    public required Guid Aaguid { get; init; }

    /// <summary>
    /// Gets the members of the stored data this version doesn't know, which are written back unchanged.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
