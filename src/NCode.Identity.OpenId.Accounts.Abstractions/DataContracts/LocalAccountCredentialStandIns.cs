// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Accounts.DataContracts;

/// <summary>
/// Finds the credentials of a local account that stand in for an authenticator and are useless without one, from the
/// kinds that each <see cref="ILocalAccountStandInKindProvider"/> names.
/// </summary>
/// <param name="providers">The providers of the stand-in kinds.</param>
// See ADR-1566.
[PublicAPI]
public sealed class LocalAccountCredentialStandIns(
    IEnumerable<ILocalAccountStandInKindProvider> providers
)
{
    /// <summary>
    /// Gets the kinds that stand in for an authenticator, which are read on first use.
    /// </summary>
    private Lazy<HashSet<string>> Kinds { get; } = new(() => ReadKinds(providers));

    /// <summary>
    /// Reads the kinds that each provider names.
    /// </summary>
    /// <param name="providers">The providers of the stand-in kinds.</param>
    /// <returns>The kinds.</returns>
    private static HashSet<string> ReadKinds(
        IEnumerable<ILocalAccountStandInKindProvider> providers
    )
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var provider in providers)
        {
            foreach (var kind in provider.GetStandInKinds())
            {
                kinds.Add(kind);
            }
        }

        return kinds;
    }

    /// <summary>
    /// Determines whether a kind of credential only stands in for an authenticator.
    /// </summary>
    /// <param name="kind">The kind of the credential.</param>
    /// <returns><see langword="true"/> when a provider names <paramref name="kind"/>; otherwise,
    /// <see langword="false"/>.</returns>
    public bool IsStandIn(string kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return Kinds.Value.Contains(kind);
    }

    /// <summary>
    /// Finds the credentials that remain once the last authenticator of an account is gone.
    /// </summary>
    /// <param name="remaining">The credentials that an account keeps.</param>
    /// <returns>Every credential of <paramref name="remaining"/> when each is of a stand-in kind, otherwise none, and
    /// none when <paramref name="remaining"/> is empty.</returns>
    public IReadOnlyList<PersistedLocalAccountCredential> FindOrphaned(
        IReadOnlyCollection<PersistedLocalAccountCredential> remaining
    )
    {
        ArgumentNullException.ThrowIfNull(remaining);

        var orphaned = new List<PersistedLocalAccountCredential>();
        foreach (var credential in remaining)
        {
            if (!IsStandIn(credential.Kind))
            {
                return [];
            }

            orphaned.Add(credential);
        }

        return orphaned;
    }
}
