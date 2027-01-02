// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Defines the error codes that a refused WebAuthn ceremony names. The vocabulary is open: a verifier may name a code
/// of its own.
/// </summary>
// See ADR-1568.
[PublicAPI]
public static class WebAuthnErrors
{
    /// <summary>
    /// The response is not the JSON or the structure that WebAuthn defines.
    /// </summary>
    public const string MalformedResponse = "malformed_response";

    /// <summary>
    /// The type of the client data is not the one of the ceremony.
    /// </summary>
    public const string WrongType = "wrong_type";

    /// <summary>
    /// The challenge of the response is not the one of the options.
    /// </summary>
    public const string ChallengeMismatch = "challenge_mismatch";

    /// <summary>
    /// The origin of the response is not the accepted origin.
    /// </summary>
    public const string OriginMismatch = "origin_mismatch";

    /// <summary>
    /// The response was made from a cross-origin frame.
    /// </summary>
    public const string CrossOrigin = "cross_origin";

    /// <summary>
    /// The hash of the relying party identifier is not the one of the authenticator data.
    /// </summary>
    public const string RelyingPartyMismatch = "relying_party_mismatch";

    /// <summary>
    /// The authenticator data does not set the user present flag.
    /// </summary>
    public const string UserNotPresent = "user_not_present";

    /// <summary>
    /// The authenticator data sets the backed up flag without the backup eligible flag.
    /// </summary>
    public const string InvalidBackupFlags = "invalid_backup_flags";

    /// <summary>
    /// The signature algorithm of the credential is not registered.
    /// </summary>
    public const string UnsupportedAlgorithm = "unsupported_algorithm";

    /// <summary>
    /// The public key is malformed or does not suit its algorithm.
    /// </summary>
    public const string InvalidPublicKey = "invalid_public_key";

    /// <summary>
    /// The credential identifier is longer than WebAuthn allows.
    /// </summary>
    public const string CredentialIdTooLong = "credential_id_too_long";

    /// <summary>
    /// The credential of the response is not one of the allowed credentials.
    /// </summary>
    public const string UnknownCredential = "unknown_credential";

    /// <summary>
    /// The user handle of the response is not the one of the account.
    /// </summary>
    public const string UserHandleMismatch = "user_handle_mismatch";

    /// <summary>
    /// The backup eligibility of the credential differs from the one that was stored.
    /// </summary>
    public const string BackupEligibilityChanged = "backup_eligibility_changed";

    /// <summary>
    /// The signature does not verify against the public key.
    /// </summary>
    public const string InvalidSignature = "invalid_signature";

    /// <summary>
    /// The signature counter did not advance, which suggests a cloned authenticator.
    /// </summary>
    public const string SignatureCounterNotAdvanced = "signature_counter_not_advanced";
}
