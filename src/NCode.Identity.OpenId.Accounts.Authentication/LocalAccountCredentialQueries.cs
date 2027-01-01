// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Accounts.DataContracts;

namespace NCode.Identity.OpenId.Accounts.Authentication;

/// <summary>
/// Selects among the second-factor credentials of an account by their kind and their identifier, each compared by
/// ordinal.
/// </summary>
internal static class LocalAccountCredentialQueries
{
    /// <summary>
    /// Determines whether a credential has an identifier.
    /// </summary>
    /// <param name="credential">The credential.</param>
    /// <param name="credentialId">The identifier.</param>
    /// <returns><see langword="true"/> when the credential has the identifier.</returns>
    public static bool HasId(
        this PersistedLocalAccountCredential credential,
        string credentialId
    ) => string.Equals(credential.CredentialId, credentialId, StringComparison.Ordinal);

    /// <summary>
    /// Selects the credentials of a kind, in the order the store lists them.
    /// </summary>
    /// <param name="credentials">The credentials of the account.</param>
    /// <param name="kind">The kind.</param>
    /// <returns>The credentials of the kind.</returns>
    public static IReadOnlyList<PersistedLocalAccountCredential> OfKind(
        this IReadOnlyList<PersistedLocalAccountCredential> credentials,
        string kind
    )
    {
        var selected = new List<PersistedLocalAccountCredential>(credentials.Count);
        foreach (var credential in credentials)
        {
            if (string.Equals(credential.Kind, kind, StringComparison.Ordinal))
                selected.Add(credential);
        }

        return selected;
    }

    /// <summary>
    /// Finds the credential that has an identifier.
    /// </summary>
    /// <param name="credentials">The credentials of the account.</param>
    /// <param name="credentialId">The identifier.</param>
    /// <returns>The credential, or <see langword="null"/> when the account holds none with the identifier.</returns>
    public static PersistedLocalAccountCredential? FindOrDefault(
        this IReadOnlyList<PersistedLocalAccountCredential> credentials,
        string credentialId
    )
    {
        foreach (var credential in credentials)
        {
            if (credential.HasId(credentialId))
                return credential;
        }

        return null;
    }
}
