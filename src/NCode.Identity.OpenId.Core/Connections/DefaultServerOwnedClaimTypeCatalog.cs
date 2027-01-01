// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Settings;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Provides the default implementation of <see cref="IServerOwnedClaimTypeCatalog"/> over the registered
/// <see cref="ServerOwnedClaimType"/> data sources.
/// </summary>
/// <remarks>
/// <para>
/// The claim types are static, so the constructor reads each data source once and does not watch its change token.
/// </para>
/// <para>
/// The constructor throws an <see cref="InvalidOperationException"/> when a claim type has a blank name or two have the
/// same name, compared without regard to case.
/// </para>
/// </remarks>
// See ADR-1564.
internal class DefaultServerOwnedClaimTypeCatalog(
    IEnumerable<ICollectionDataSource<ServerOwnedClaimType>> dataSources
) : IServerOwnedClaimTypeCatalog
{
    /// <summary>
    /// Indexes the registered claim types by their names.
    /// </summary>
    /// <param name="dataSources">The data sources that contribute the claim types.</param>
    /// <returns>The claim types keyed by name, without regard to case.</returns>
    /// <exception cref="InvalidOperationException">A claim type has no name, or two claim types share a
    /// name.</exception>
    private static FrozenDictionary<string, ServerOwnedClaimType> Index(
        IEnumerable<ICollectionDataSource<ServerOwnedClaimType>> dataSources
    )
    {
        var claimTypesByName = new Dictionary<string, ServerOwnedClaimType>(
            StringComparer.OrdinalIgnoreCase
        );
        foreach (var dataSource in dataSources)
        {
            foreach (var claimType in dataSource.Collection)
            {
                var name = claimType.Name;
                if (string.IsNullOrWhiteSpace(name))
                {
                    var dataSourceType = dataSource.GetType().FullName;
                    throw new InvalidOperationException(
                        $"The data source '{dataSourceType}' has a server-owned claim type with a null, empty or whitespace name."
                    );
                }

                if (!claimTypesByName.TryAdd(name, claimType))
                {
                    throw new InvalidOperationException(
                        $"The server-owned claim type '{name}' is registered more than once."
                    );
                }
            }
        }

        return claimTypesByName.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines whether a claim type carries the subject of a tenant.
    /// </summary>
    /// <param name="claimType">The claim type to check, compared without regard to case.</param>
    /// <param name="settings">The effective settings of the tenant.</param>
    /// <returns><see langword="true"/> when the tenant's <c>subject_claim_types</c> setting lists the claim type;
    /// otherwise, <see langword="false"/>.</returns>
    private static bool IsSubject(string claimType, IReadOnlySettingCollection settings)
    {
        var subjectClaimTypes = settings.GetValue(OpenIdSettingKeys.SubjectClaimTypes);
        return subjectClaimTypes.Contains(claimType, StringComparer.OrdinalIgnoreCase);
    }

    private FrozenDictionary<string, ServerOwnedClaimType> ClaimTypesByName { get; } =
        Index(dataSources);

    /// <inheritdoc />
    public IReadOnlyCollection<ServerOwnedClaimType> ClaimTypes => ClaimTypesByName.Values;

    /// <inheritdoc />
    public bool IsServerOwned(string claimType, IReadOnlySettingCollection settings)
    {
        ArgumentNullException.ThrowIfNull(claimType);
        ArgumentNullException.ThrowIfNull(settings);

        return ClaimTypesByName.ContainsKey(claimType) || IsSubject(claimType, settings);
    }

    /// <inheritdoc />
    public bool CanLocalAccountHold(string claimType, IReadOnlySettingCollection settings)
    {
        ArgumentNullException.ThrowIfNull(claimType);
        ArgumentNullException.ThrowIfNull(settings);

        if (
            ClaimTypesByName.TryGetValue(claimType, out var serverOwned)
            && !serverOwned.CanLocalAccountHold
        )
        {
            return false;
        }

        return !IsSubject(claimType, settings);
    }
}
