// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Accounts.DataContracts;

/// <summary>
/// Finds the credentials of a local account that stand in for another credential and are useless without one.
/// </summary>
// See ADR-1566.
[PublicAPI]
public static class LocalAccountCredentialStandIns
{
    /// <summary>
    /// Specifies the kind of a set of recovery codes, which is the value of the recovery-code second factor's kind.
    /// </summary>
    public const string RecoveryCodeKind = "recovery_code";

    /// <summary>
    /// Finds the sets of recovery codes that remain once the last authenticator of an account is gone.
    /// </summary>
    /// <param name="remaining">The credentials that an account keeps.</param>
    /// <returns>The recovery-code credentials of <paramref name="remaining"/> when no credential of another kind is in
    /// it, otherwise none.</returns>
    public static IReadOnlyList<PersistedLocalAccountCredential> FindOrphaned(
        IReadOnlyCollection<PersistedLocalAccountCredential> remaining
    )
    {
        ArgumentNullException.ThrowIfNull(remaining);

        var orphaned = new List<PersistedLocalAccountCredential>();
        foreach (var credential in remaining)
        {
            if (!string.Equals(credential.Kind, RecoveryCodeKind, StringComparison.Ordinal))
            {
                return [];
            }

            orphaned.Add(credential);
        }

        return orphaned;
    }
}
