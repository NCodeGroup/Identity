// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace NCode.Identity.OpenId.Authentication.Auditing;

/// <summary>
/// Writes the audit details that identify a second-factor credential, which each event about one shares.
/// </summary>
// See ADR-1566.
internal static class SecondFactorCredentialDetails
{
    /// <summary>
    /// The name of the field that holds the kind of the second factor.
    /// </summary>
    private const string KindField = "kind";

    /// <summary>
    /// The name of the field that holds the identifier of the credential.
    /// </summary>
    private const string CredentialIdField = "credential_id";

    /// <summary>
    /// Writes the kind and the identifier of a credential.
    /// </summary>
    /// <param name="writer">The writer of the event's details.</param>
    /// <param name="kind">The kind of the second factor.</param>
    /// <param name="credentialId">The identifier of the credential.</param>
    public static void Write(Utf8JsonWriter writer, string kind, string credentialId)
    {
        writer.WriteString(KindField, kind);
        writer.WriteString(CredentialIdField, credentialId);
    }
}
