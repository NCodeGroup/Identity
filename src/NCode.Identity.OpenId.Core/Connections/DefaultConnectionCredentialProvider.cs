// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Secrets.Persistence.Protection;
using NCode.Secrets;
using NCode.Secrets.Keys;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Provides the default implementation of <see cref="IConnectionCredentialProvider"/> over the tenant's
/// <see cref="IConnectionStore"/>, unprotecting only the credentials that fit the use with the tenant's master keys.
/// </summary>
// See ADR-1563 and ADR-1235.
internal sealed class DefaultConnectionCredentialProvider(
    IStoreManagerFactory storeManagerFactory,
    IAmbientTenantAccessor ambientTenantAccessor,
    ISecretProtectorProvider secretProtectorProvider,
    ISecretSerializer secretSerializer,
    TimeProvider timeProvider
) : IConnectionCredentialProvider
{
    /// <summary>
    /// Determines whether a secret is a key pair that the connection decrypts with: one whose use is <c>enc</c>.
    /// </summary>
    /// <param name="secret">The stored secret.</param>
    /// <returns><see langword="true"/> when the secret decrypts; <see langword="false"/> when the connection presents
    /// or signs with it.</returns>
    private static bool IsForEncryption(PersistedSecret secret) =>
        string.Equals(secret.Use, SecretKeyUses.Encryption, StringComparison.Ordinal);

    /// <summary>
    /// Gets the factory of the unit of work that each read of the secrets opens.
    /// </summary>
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    /// <summary>
    /// Gets the accessor that scopes a read to the tenant of the connection.
    /// </summary>
    private IAmbientTenantAccessor AmbientTenantAccessor { get; } = ambientTenantAccessor;

    /// <summary>
    /// Gets the provider of the protector that unprotects the secrets under the tenant's master keys.
    /// </summary>
    private ISecretProtectorProvider SecretProtectorProvider { get; } = secretProtectorProvider;

    /// <summary>
    /// Gets the serializer that turns a stored secret into its key.
    /// </summary>
    private ISecretSerializer SecretSerializer { get; } = secretSerializer;

    /// <summary>
    /// Gets the clock that a secret's active window and expiry are judged by.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public async ValueTask<ConnectionCredentials> GetActiveAsync(
        ResolvedConnection connection,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(connection);

        var now = TimeProvider.GetUtcNow();
        return await GetCredentialsAsync(
            connection,
            secret => !IsForEncryption(secret) && secret.IsActive(now),
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async ValueTask<ConnectionCredentials> GetDecryptionKeysAsync(
        ResolvedConnection connection,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(connection);

        var now = TimeProvider.GetUtcNow();
        return await GetCredentialsAsync(
            connection,
            secret => IsForEncryption(secret) && !secret.IsExpired(now),
            cancellationToken
        );
    }

    /// <summary>
    /// Reads the connection's secrets, keeps those that fit a use and unprotects them, the one that activated last
    /// first.
    /// </summary>
    /// <param name="connection">The connection whose secrets are read.</param>
    /// <param name="fits">Decides whether a secret fits the use.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The unprotected credentials.</returns>
    private async ValueTask<ConnectionCredentials> GetCredentialsAsync(
        ResolvedConnection connection,
        Func<PersistedSecret, bool> fits,
        CancellationToken cancellationToken
    )
    {
        var tenantId = connection.Connection.TenantId;
        var secrets = await ReadSecretsAsync(tenantId, connection.ConnectionId, cancellationToken);

        // Of two secrets that activate together, the one created last comes first; the identifier settles the rest, so
        // every replica prefers the same one.
        var selected = secrets
            .Where(fits)
            .OrderByDescending(secret => secret.ActivatesWhen)
            .ThenByDescending(secret => secret.CreatedWhen)
            .ThenBy(secret => secret.SecretId, StringComparer.Ordinal)
            .ToList();
        if (selected.Count == 0)
        {
            return new ConnectionCredentials([]);
        }

        var owner = SecretOwner.ForTenant(tenantId);
        var protector = await SecretProtectorProvider.GetProtectorForSecretsAsync(
            owner,
            selected,
            cancellationToken
        );
        return Deserialize(protector, selected);
    }

    /// <summary>
    /// Reads the secrets of a connection from the store of its tenant.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant that owns the connection.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The secrets, which are empty when the connection does not exist.</returns>
    private async ValueTask<IReadOnlyCollection<PersistedSecret>> ReadSecretsAsync(
        string tenantId,
        string connectionId,
        CancellationToken cancellationToken
    )
    {
        using var tenantScope = AmbientTenantAccessor.BeginScope(tenantId);
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IConnectionStore>();
        var secrets = await store.GetSecretsOrDefaultAsync(connectionId, cancellationToken);
        return secrets?.Value ?? [];
    }

    /// <summary>
    /// Unprotects secrets in their order. The caller receives no credential when one cannot be read, so the ones read
    /// are disposed first.
    /// </summary>
    /// <param name="protector">The protector of the tenant that owns the secrets.</param>
    /// <param name="secrets">The secrets to unprotect.</param>
    /// <returns>The unprotected credentials.</returns>
    private ConnectionCredentials Deserialize(
        ISecretProtector protector,
        List<PersistedSecret> secrets
    )
    {
        var keys = new List<SecretKey>(secrets.Count);
        try
        {
            foreach (var secret in secrets)
            {
                var key = SecretSerializer.DeserializeSecret(protector, secret);
                keys.Add(key);
            }
        }
        catch
        {
            var unreturned = new ConnectionCredentials(keys);
            unreturned.Dispose();
            throw;
        }

        return new ConnectionCredentials(keys);
    }
}
