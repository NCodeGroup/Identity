// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Identity.Cryptography;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.PrincipalResolution;

/// <summary>
/// Provides the default implementation of <see cref="IPrincipalResolver"/>. The subject of a caller the server issued
/// it to is interpreted first as a server-owned <c>PrincipalId</c>, then as the principal of a client acting for
/// itself, which resolves while the client is enabled and to none when it is disabled. That subject is derived through
/// the environment's host-configured <c>GetSubjectId</c>. An identity that a connection authenticated is found by its
/// connection and its subject alone, and provisioned on first sight under the principal the linking policy decides on.
/// </summary>
// See ADR-1035, ADR-1053, ADR-1466 and ADR-1564.
internal class DefaultPrincipalResolver(
    IStoreManagerFactory storeManagerFactory,
    ICryptoService cryptoService,
    IFederatedIdentityLinkingPolicy linkingPolicy,
    IClientPrincipalResolver clientPrincipalResolver
) : IPrincipalResolver
{
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;
    private ICryptoService CryptoService { get; } = cryptoService;
    private IFederatedIdentityLinkingPolicy LinkingPolicy { get; } = linkingPolicy;
    private IClientPrincipalResolver ClientPrincipalResolver { get; } = clientPrincipalResolver;

    /// <inheritdoc />
    public async ValueTask<string?> ResolvePrincipalIdOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal user,
        IStoreManager storeManager,
        CancellationToken cancellationToken
    )
    {
        var subject = openIdContext.GetSubjectId(user);
        if (string.IsNullOrEmpty(subject))
        {
            return null;
        }

        var principalStore = storeManager.GetStore<IFederatedPrincipalStore>();
        var existingPrincipal = await principalStore.GetOrDefaultAsync(subject, cancellationToken);
        if (existingPrincipal is not null)
        {
            return existingPrincipal.PrincipalId;
        }

        // Otherwise the subject may be the principal of the client that is acting for itself.
        var actingClient = await ClientPrincipalResolver.GetActingClientOrDefaultAsync(
            openIdContext,
            user,
            storeManager,
            cancellationToken
        );
        return actingClient is { IsDisabled: false } ? actingClient.PrincipalId : null;
    }

    /// <inheritdoc />
    public async ValueTask<string> ResolvePrincipalIdAsync(
        OpenIdContext openIdContext,
        ConnectionIdentity identity,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(identity.Subject);
        if (!identity.Connection.Connection.IsEnabled)
        {
            throw new InvalidOperationException(
                $"The connection '{identity.Connection.ConnectionId}' is disabled, so it authenticates no identity."
            );
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var identityStore = storeManager.GetStore<IFederatedIdentityStore>();
        var existingIdentity = await identityStore.GetByConnectionSubjectAsync(
            identity.Connection.ConnectionId,
            identity.Subject,
            cancellationToken
        );
        if (existingIdentity is not null)
        {
            return existingIdentity.PrincipalId;
        }

        var principalId = await ProvisionAsync(
            openIdContext,
            identity,
            storeManager,
            cancellationToken
        );
        await storeManager.SaveChangesAsync(cancellationToken);
        return principalId;
    }

    /// <summary>
    /// Provisions an identity that its connection authenticated for the first time, attached to the principal the
    /// linking policy finds or to a new one.
    /// </summary>
    /// <param name="openIdContext">The context of the request, whose tenant owns the identity.</param>
    /// <param name="identity">The identity to provision.</param>
    /// <param name="storeManager">The store manager whose unit of work the provisioning participates in.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The identifier of the principal that owns the identity.</returns>
    private async ValueTask<string> ProvisionAsync(
        OpenIdContext openIdContext,
        ConnectionIdentity identity,
        IStoreManager storeManager,
        CancellationToken cancellationToken
    )
    {
        var decision = await LinkingPolicy.ResolveLinkAsync(
            openIdContext,
            identity,
            storeManager,
            cancellationToken
        );

        var tenantId = openIdContext.Tenant.TenantId;
        var principalId = decision.LinkedPrincipalId;
        if (principalId is null)
        {
            principalId = CryptoService.GenerateResourceId();
            var federatedPrincipal = new PersistedFederatedPrincipal
            {
                TenantId = tenantId,
                PrincipalId = principalId,
                ConcurrencyToken = string.Empty,
            };
            var principalStore = storeManager.GetStore<IFederatedPrincipalStore>();
            await principalStore.AddAsync(federatedPrincipal, cancellationToken);
        }

        var federatedIdentity = new PersistedFederatedIdentity
        {
            TenantId = tenantId,
            FederatedIdentityId = CryptoService.GenerateResourceId(),
            PrincipalId = principalId,
            ConnectionId = identity.Connection.ConnectionId,
            Issuer = identity.Issuer,
            Subject = identity.Subject,
            JoinKey = decision.JoinKey,
            ConcurrencyToken = string.Empty,
        };
        var identityStore = storeManager.GetStore<IFederatedIdentityStore>();
        await identityStore.AddAsync(federatedIdentity, cancellationToken);

        return principalId;
    }
}
