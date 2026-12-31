// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Identity.Cryptography;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;
using NCode.Jose;

namespace NCode.Identity.OpenId.PrincipalResolution;

/// <summary>
/// Provides the default implementation of <see cref="IPrincipalResolver"/>, which resolves an authenticated caller to a
/// federated principal: the subject claim is interpreted first as a server-owned <c>PrincipalId</c>, then as the
/// principal of a client acting for itself and, when neither matches, as the subject of the connection that the
/// server-owned connection claim names. A client acting for itself resolves to its principal while the client is
/// enabled and to none when it is disabled, and is never provisioned as a federated principal. Only a principal whose
/// connection claim names an enabled connection is looked up or provisioned. The subject is derived through the
/// environment's host-configured <c>GetSubjectId</c>.
/// </summary>
// See ADR-1053, ADR-1466 and ADR-1535.
internal class DefaultPrincipalResolver(
    IStoreManagerFactory storeManagerFactory,
    ICryptoService cryptoService,
    IFederatedIdentityLinkingPolicy linkingPolicy,
    IClientPrincipalResolver clientPrincipalResolver,
    IConnectionResolver connectionResolver
) : IPrincipalResolver
{
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;
    private ICryptoService CryptoService { get; } = cryptoService;
    private IFederatedIdentityLinkingPolicy LinkingPolicy { get; } = linkingPolicy;
    private IClientPrincipalResolver ClientPrincipalResolver { get; } = clientPrincipalResolver;
    private IConnectionResolver ConnectionResolver { get; } = connectionResolver;

    /// <summary>
    /// Resolves the enabled connection that the user's server-owned connection claim names.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="user">The user whose claims carry the connection claim.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The connection, or <see langword="null"/> when the claim is absent or the connection is
    /// disabled.</returns>
    private async ValueTask<ResolvedConnection?> ResolveEnabledConnectionAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal user,
        CancellationToken cancellationToken
    )
    {
        var connectionId = user.FindFirstValue(ConnectionClaimTypes.Connection);
        if (string.IsNullOrEmpty(connectionId))
        {
            return null;
        }

        var connection = await ConnectionResolver.GetByIdOrDefaultAsync(
            openIdContext,
            connectionId,
            cancellationToken
        );
        return connection is { Connection.IsEnabled: true } ? connection : null;
    }

    private async ValueTask<(
        bool IsActingClient,
        string? PrincipalId,
        ResolvedConnection? Connection
    )> FindPrincipalIdAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal user,
        IStoreManager storeManager,
        CancellationToken cancellationToken
    )
    {
        var subject = openIdContext.GetSubjectId(user);
        if (string.IsNullOrEmpty(subject))
        {
            return (false, null, null);
        }

        // The subject may already be a server-owned PrincipalId (the steady state, where the server issued the token).
        var principalStore = storeManager.GetStore<IFederatedPrincipalStore>();
        var existingPrincipal = await principalStore.GetOrDefaultAsync(subject, cancellationToken);
        if (existingPrincipal is not null)
        {
            return (false, existingPrincipal.PrincipalId, null);
        }

        // Otherwise the subject may be the principal of the client that is acting for itself.
        var actingClient = await ClientPrincipalResolver.GetActingClientOrDefaultAsync(
            openIdContext,
            user,
            storeManager,
            cancellationToken
        );
        if (actingClient is not null)
        {
            return (true, actingClient.IsDisabled ? null : actingClient.PrincipalId, null);
        }

        // Otherwise the subject is a value of the connection that the server-owned connection claim names.
        var connection = await ResolveEnabledConnectionAsync(
            openIdContext,
            user,
            cancellationToken
        );
        if (connection is null)
        {
            return (false, null, null);
        }

        var identityStore = storeManager.GetStore<IFederatedIdentityStore>();
        var identity = await identityStore.GetByConnectionSubjectAsync(
            connection.ConnectionId,
            subject,
            cancellationToken
        );
        return (false, identity?.PrincipalId, connection);
    }

    /// <inheritdoc />
    public async ValueTask<string?> ResolvePrincipalIdOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal user,
        IStoreManager storeManager,
        CancellationToken cancellationToken
    )
    {
        var found = await FindPrincipalIdAsync(
            openIdContext,
            user,
            storeManager,
            cancellationToken
        );
        return found.PrincipalId;
    }

    /// <inheritdoc />
    public async ValueTask<string> ResolvePrincipalIdAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal user,
        IStoreManager storeManager,
        CancellationToken cancellationToken
    )
    {
        var found = await FindPrincipalIdAsync(
            openIdContext,
            user,
            storeManager,
            cancellationToken
        );
        if (found.PrincipalId is not null)
        {
            return found.PrincipalId;
        }

        // A client acting for itself is never provisioned as a federated principal.
        if (found.IsActingClient)
        {
            return string.Empty;
        }

        var subject = openIdContext.GetSubjectId(user);

        // Without a subject and an enabled connection we cannot form a durable identity for idempotent lookup, so the
        // subject value is used as-is: for a non-federated caller the subject is already the principal reference, and
        // provisioning on every sight would create duplicates (ADR-1035).
        var connection = found.Connection;
        if (string.IsNullOrEmpty(subject) || connection is null)
        {
            return subject ?? string.Empty;
        }

        var identity = new ConnectionIdentity
        {
            Connection = connection,
            Subject = subject,
            Issuer = user.FindFirstValue(JoseClaimNames.Payload.Iss),
            User = user,
        };
        return await ProvisionAsync(openIdContext, identity, storeManager, cancellationToken);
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

    /// <inheritdoc />
    public async ValueTask<string> ResolvePrincipalIdAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal user,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var principalId = await ResolvePrincipalIdAsync(
            openIdContext,
            user,
            storeManager,
            cancellationToken
        );
        await storeManager.SaveChangesAsync(cancellationToken);

        // A caller with no resolvable upstream identity has no provisioned principal; its raw subject is already the
        // reference (ADR-1035), so fall back to it rather than returning an empty subject.
        return string.IsNullOrEmpty(principalId)
            ? openIdContext.GetSubjectId(user) ?? string.Empty
            : principalId;
    }
}
