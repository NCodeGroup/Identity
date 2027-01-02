// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Management.Endpoints.Connections;

// See ADR-1535.
/// <summary>
/// Asks the registered <see cref="IConnectionDependentSource"/>s whether a connection holds federated identities or
/// local accounts.
/// </summary>
internal sealed class ConnectionDependentSources(IEnumerable<IConnectionDependentSource> sources)
{
    private ImmutableArray<IConnectionDependentSource> Sources { get; } = [.. sources];

    /// <summary>
    /// Determines whether a connection holds federated identities or local accounts, as the registered
    /// <see cref="IConnectionDependentSource"/>s report.
    /// </summary>
    /// <param name="storeManager">The store manager of the connection's tenant.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns><see langword="true"/> when any source reports a dependent.</returns>
    public async ValueTask<bool> HasDependentsAsync(
        IStoreManager storeManager,
        PersistedConnection connection,
        CancellationToken cancellationToken
    )
    {
        foreach (var source in Sources)
        {
            if (await source.HasDependentsAsync(storeManager, connection, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }
}
