// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Accounts.Stores;

/// <summary>
/// Stages the principal that owns a local account with the account's federated identity, under which a sign-in with the
/// account resolves that principal: the account's connection, with the account's identifier as its subject and no
/// issuer or join key.
/// </summary>
[PublicAPI]
public static class LocalAccountPrincipals
{
    /// <summary>
    /// Stages a principal for a local account, with the account's federated identity, which names the principal.
    /// </summary>
    /// <param name="storeManager">The <see cref="IStoreManager"/> that stages the principal and the identity.</param>
    /// <param name="account">The local account that the principal owns.</param>
    /// <param name="principal">The principal to stage, in the account's tenant.</param>
    /// <param name="federatedIdentityId">The identifier of the federated identity to stage.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> that completes when the principal and the identity are staged.</returns>
    public static async ValueTask StageAsync(
        IStoreManager storeManager,
        PersistedLocalAccount account,
        PersistedFederatedPrincipal principal,
        string federatedIdentityId,
        CancellationToken cancellationToken
    )
    {
        var principalStore = storeManager.GetStore<IFederatedPrincipalStore>();
        await principalStore.AddAsync(principal, cancellationToken);

        var identity = new PersistedFederatedIdentity
        {
            TenantId = account.TenantId,
            FederatedIdentityId = federatedIdentityId,
            PrincipalId = principal.PrincipalId,
            ConnectionId = account.ConnectionId,
            Issuer = null,
            Subject = account.LocalAccountId,
            JoinKey = null,
            ConcurrencyToken = string.Empty,
        };
        var identityStore = storeManager.GetStore<IFederatedIdentityStore>();
        await identityStore.AddAsync(identity, cancellationToken);
    }
}
