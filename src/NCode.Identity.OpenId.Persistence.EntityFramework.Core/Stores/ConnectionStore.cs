// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.EntityFramework.Core.Entities;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Core.Stores;

/// <summary>
/// Provides a default implementation of <see cref="IConnectionStore"/> that uses Entity Framework Core for persistence.
/// A lookup sees a connection added earlier in the same unit of work.
/// </summary>
internal sealed class ConnectionStore(
    IStoreProvider storeProvider,
    ISurrogateKeyGenerator keyGenerator,
    IPageCursorProtector cursorProtector,
    OpenIdDbContext openIdDbContext
) : CoreBaseStoreWithResourceId<PersistedConnection, ConnectionEntity>, IConnectionStore
{
    /// <inheritdoc />
    protected override IStoreProvider StoreProvider { get; } = storeProvider;

    /// <inheritdoc />
    protected override ISurrogateKeyGenerator KeyGenerator { get; } = keyGenerator;

    /// <inheritdoc />
    protected override IPageCursorProtector CursorProtector { get; } = cursorProtector;

    /// <inheritdoc />
    protected override OpenIdDbContext DbContext { get; } = openIdDbContext;

    /// <summary>
    /// Gets the columns that a sign-in reads of a connection. The query neither joins nor tracks the secrets.
    /// </summary>
    private static Expression<
        Func<ConnectionEntity, ConnectionSignInProjection>
    > SignInProjection { get; } =
        entity => new ConnectionSignInProjection
        {
            TenantId = entity.Tenant.TenantId,
            ConnectionId = entity.ConnectionId,
            Name = entity.Name,
            Strategy = entity.Strategy,
            DisplayName = entity.DisplayName,
            IsEnabled = entity.IsEnabled,
            Options = entity.OptionsJson,
            Settings = entity.SettingsJson,
        };

    /// <summary>
    /// Gets the columns that a list of connections reads, with the surrogate key that a page continues from. The query
    /// neither joins nor tracks the secrets.
    /// </summary>
    private static Expression<
        Func<ConnectionEntity, ProjectionRow<ConnectionSummaryProjection>>
    > SummaryRow { get; } =
        entity => new ProjectionRow<ConnectionSummaryProjection>
        {
            Id = entity.Id,
            Projection = new ConnectionSummaryProjection
            {
                TenantId = entity.Tenant.TenantId,
                ConnectionId = entity.ConnectionId,
                ConcurrencyToken = entity.ConcurrencyToken,
                Name = entity.Name,
                Strategy = entity.Strategy,
                DisplayName = entity.DisplayName,
                IsSystem = entity.IsSystem,
                IsEnabled = entity.IsEnabled,
                Options = entity.OptionsJson,
            },
        };

    /// <summary>
    /// Maps a <see cref="ConnectionEntity"/> to a <see cref="PersistedConnectionSecrets"/> instance.
    /// </summary>
    /// <param name="entity">The <see cref="ConnectionEntity"/> to map.</param>
    /// <returns>The secrets of the connection.</returns>
    private static PersistedConnectionSecrets MapSecrets(ConnectionEntity entity) =>
        new()
        {
            TenantId = entity.Tenant.TenantId,
            ConnectionId = entity.ConnectionId,
            ConcurrencyToken = entity.SecretsConcurrencyToken,
            Value = MapToPersistedSecrets(entity.Secrets),
        };

    /// <summary>
    /// Queries the connections of the ambient tenant with the rows that their mapping needs: the owning tenant and the
    /// secrets.
    /// </summary>
    /// <returns>The query.</returns>
    private IQueryable<ConnectionEntity> QueryConnections() =>
        DbContext
            .Connections.Include(entity => entity.Tenant)
            .Include(entity => entity.Secrets)
                .ThenInclude(connectionSecret => connectionSecret.Secret);

    /// <inheritdoc />
    protected override ValueTask<PersistedConnection> MapFromEntityAsync(
        ConnectionEntity entity,
        CancellationToken cancellationToken
    )
    {
        var tenantId = entity.Tenant.TenantId;
        var persistedConnection = new PersistedConnection
        {
            TenantId = tenantId,
            ConnectionId = entity.ConnectionId,
            ConcurrencyToken = entity.ConcurrencyToken,
            Name = entity.Name,
            Strategy = entity.Strategy,
            DisplayName = entity.DisplayName,
            IsSystem = entity.IsSystem,
            IsEnabled = entity.IsEnabled,
            Options = entity.OptionsJson,
            Settings = new PersistedConnectionSettings
            {
                TenantId = tenantId,
                ConnectionId = entity.ConnectionId,
                ConcurrencyToken = entity.SettingsConcurrencyToken,
                Value = entity.SettingsJson,
            },
            Secrets = MapSecrets(entity),
        };
        return ValueTask.FromResult(persistedConnection);
    }

    /// <inheritdoc />
    protected override async ValueTask<ConnectionEntity?> GetEntityOrDefaultAsync(
        Expression<Func<ConnectionEntity, bool>> predicate,
        CancellationToken cancellationToken
    )
    {
        var tracked = GetLocalOrDefault(predicate);
        if (tracked is null)
        {
            return await QueryConnections().FirstOrDefaultAsync(predicate, cancellationToken);
        }

        // A connection that another store tracked, such as the owner of a federated identity, lacks what
        // QueryConnections includes.
        await LoadReferenceAsync(tracked, entity => entity.Tenant, cancellationToken);
        await LoadSecretsAsync(tracked, entity => entity.Secrets, cancellationToken);
        return tracked;
    }

    /// <inheritdoc />
    protected override async ValueTask<ConnectionEntity?> GetEntityOrDefaultAsync(
        string resourceId,
        CancellationToken cancellationToken
    )
    {
        var normalizedConnectionId = Normalize(resourceId);
        return await GetEntityOrDefaultAsync(
            entity => entity.NormalizedConnectionId == normalizedConnectionId,
            cancellationToken
        );
    }

    /// <inheritdoc />
    protected override async ValueTask<IReadOnlyList<ConnectionEntity>> GetEntityPageAsync(
        Guid? afterId,
        int take,
        CancellationToken cancellationToken
    )
    {
        var query = QueryConnections();

        if (afterId is { } id)
        {
            query = query.Where(entity => entity.Id > id);
        }

        return await query.OrderBy(entity => entity.Id).Take(take).ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    protected override Guid GetSortKey(ConnectionEntity entity) => entity.Id;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<PersistedConnection>> GetAllAsync(
        CancellationToken cancellationToken
    )
    {
        var entities = await QueryConnections().ToListAsync(cancellationToken);

        // A connection added earlier in the same unit of work is not in the database yet.
        var knownIds = entities.Select(entity => entity.Id).ToHashSet();
        var addedIds = DbContext
            .Connections.Local.Where(entity =>
                DbContext.Entry(entity).State == EntityState.Added && !knownIds.Contains(entity.Id)
            )
            .Select(entity => entity.Id)
            .ToList();
        foreach (var addedId in addedIds)
        {
            var added = GetLocalOrDefault(entity => entity.Id == addedId);
            if (added is not null)
            {
                entities.Add(added);
            }
        }

        // The database collation decides the order of names, so the ordinal order is fixed in memory.
        var items = new List<PersistedConnection>(entities.Count);
        foreach (var entity in entities.OrderBy(entity => entity.Name, StringComparer.Ordinal))
        {
            var item = await MapFromEntityAsync(entity, cancellationToken);
            items.Add(item);
        }

        return items;
    }

    /// <inheritdoc />
    public async ValueTask<
        IReadOnlyList<ConnectionConfigurationProjection>
    > GetConfigurationProjectionsAsync(CancellationToken cancellationToken)
    {
        var projections = await DbContext
            .Connections.Select(entity => new ConnectionConfigurationProjection
            {
                Name = entity.Name,
                Strategy = entity.Strategy,
                DisplayName = entity.DisplayName,
                IsEnabled = entity.IsEnabled,
                Options = entity.OptionsJson,
                Settings = entity.SettingsJson,
            })
            .ToListAsync(cancellationToken);

        // The database collation decides the order of names, so the ordinal order is fixed in memory.
        projections.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        return projections;
    }

    /// <inheritdoc />
    public async ValueTask<
        IReadOnlyList<ConnectionSignInProjection>
    > GetEnabledSignInProjectionsAsync(
        IReadOnlyCollection<string>? names,
        CancellationToken cancellationToken
    )
    {
        var query = DbContext.Connections.Where(entity => entity.IsEnabled);

        if (names is not null)
        {
            var normalizedNames = names.Select(Normalize).ToList();
            query = query.Where(entity => normalizedNames.Contains(entity.NormalizedName));
        }

        var projections = await query.Select(SignInProjection).ToListAsync(cancellationToken);

        // The database collation decides the order of names, so the ordinal order is fixed in memory.
        projections.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        return projections;
    }

    /// <inheritdoc />
    public async ValueTask<ConnectionSignInProjection?> GetSignInProjectionOrDefaultAsync(
        string connectionId,
        CancellationToken cancellationToken
    )
    {
        var normalizedConnectionId = Normalize(connectionId);
        return await DbContext
            .Connections.Where(entity => entity.NormalizedConnectionId == normalizedConnectionId)
            .Select(SignInProjection)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<ConnectionSignInProjection?> GetSignInProjectionByNameOrDefaultAsync(
        string name,
        CancellationToken cancellationToken
    )
    {
        var normalizedName = Normalize(name);
        return await DbContext
            .Connections.Where(entity => entity.NormalizedName == normalizedName)
            .Select(SignInProjection)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<PagedResult<ConnectionSummaryProjection>> GetSummaryProjectionPageAsync(
        PageRequest page,
        CancellationToken cancellationToken
    )
    {
        var rows = DbContext.Connections.Select(SummaryRow);
        return await GetProjectionPageAsync(rows, page, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<
        IReadOnlyList<ConnectionSummaryProjection>
    > GetSummaryProjectionsByStrategyAsync(string strategy, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(strategy);

        var rows = await DbContext
            .Connections.Where(entity => entity.Strategy == strategy)
            .Select(SummaryRow)
            .ToListAsync(cancellationToken);

        // The database collation decides the order of names, so the ordinal order is fixed in memory.
        return rows.Select(row => row.Projection)
            .OrderBy(projection => projection.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <inheritdoc />
    public async ValueTask<PersistedConnection?> GetByNameOrDefaultAsync(
        string name,
        CancellationToken cancellationToken
    )
    {
        var normalizedName = Normalize(name);
        return await GetOrDefaultAsync(
            entity => entity.NormalizedName == normalizedName,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public override async ValueTask AddAsync(
        PersistedConnection persistedConnection,
        CancellationToken cancellationToken
    )
    {
        var tenantEntity = await GetTenantEntityAsync(
            persistedConnection.TenantId,
            cancellationToken
        );

        // The interceptor leaves a pre-seeded insert token intact (ADR-1012); the sub-resource version columns are
        // manual.
        persistedConnection.ConcurrencyToken = NextConcurrencyToken();
        persistedConnection.Settings.ConcurrencyToken = NextConcurrencyToken();
        persistedConnection.Secrets.ConcurrencyToken = NextConcurrencyToken();

        var secrets = new List<ConnectionSecretEntity>(persistedConnection.Secrets.Value.Count);
        var connectionEntity = new ConnectionEntity
        {
            Id = NextId(),
            TenantId = tenantEntity.Id,
            NormalizedTenantId = tenantEntity.NormalizedTenantId,
            ConnectionId = persistedConnection.ConnectionId,
            NormalizedConnectionId = Normalize(persistedConnection.ConnectionId),
            Name = persistedConnection.Name,
            NormalizedName = Normalize(persistedConnection.Name),
            Strategy = persistedConnection.Strategy,
            DisplayName = persistedConnection.DisplayName,
            IsSystem = persistedConnection.IsSystem,
            IsEnabled = persistedConnection.IsEnabled,
            OptionsJson = persistedConnection.Options,
            SettingsJson = persistedConnection.Settings.Value,
            ConcurrencyToken = persistedConnection.ConcurrencyToken,
            SettingsConcurrencyToken = persistedConnection.Settings.ConcurrencyToken,
            SecretsConcurrencyToken = persistedConnection.Secrets.ConcurrencyToken,
            Tenant = tenantEntity,
            Secrets = secrets,
        };

        foreach (var persistedSecret in persistedConnection.Secrets.Value)
        {
            var connectionSecretEntity = CreateSecretEntity(connectionEntity, persistedSecret);
            secrets.Add(connectionSecretEntity);
        }

        // Adding the connection adds the secrets it holds.
        await DbContext.Connections.AddAsync(connectionEntity, cancellationToken);
    }

    /// <inheritdoc />
    public override async ValueTask UpdateAsync(
        PersistedConnection persistedConnection,
        CancellationToken cancellationToken
    )
    {
        var connectionEntity = await GetEntityAsync(
            persistedConnection.ConnectionId,
            cancellationToken
        );

        if (
            !string.Equals(
                persistedConnection.ConcurrencyToken,
                connectionEntity.ConcurrencyToken,
                StringComparison.Ordinal
            )
        )
        {
            throw new StoreConcurrencyException(
                "The connection has been modified by another process. Please reload and try again."
            );
        }

        // The row-level ConcurrencyToken is regenerated by the interceptor on save (ADR-1012).
        connectionEntity.DisplayName = persistedConnection.DisplayName;
        connectionEntity.IsEnabled = persistedConnection.IsEnabled;
        connectionEntity.OptionsJson = persistedConnection.Options;
    }

    /// <inheritdoc />
    public async ValueTask UpdateSettingsAsync(
        PersistedConnectionSettings persistedConnectionSettings,
        CancellationToken cancellationToken
    )
    {
        var connectionId = persistedConnectionSettings.ConnectionId;
        var connectionEntity = await GetEntityAsync(connectionId, cancellationToken);

        if (
            !string.Equals(
                persistedConnectionSettings.ConcurrencyToken,
                connectionEntity.SettingsConcurrencyToken,
                StringComparison.Ordinal
            )
        )
        {
            throw new StoreConcurrencyException(
                $"The settings for the connection with ConnectionId='{connectionId}' have been modified by another process. Please reload and try again."
            );
        }

        var nextConcurrencyToken = NextConcurrencyToken();

        connectionEntity.SettingsConcurrencyToken = nextConcurrencyToken;
        connectionEntity.SettingsJson = persistedConnectionSettings.Value;

        DbContext.Connections.Update(connectionEntity);

        persistedConnectionSettings.ConcurrencyToken = nextConcurrencyToken;
    }

    /// <inheritdoc />
    public async ValueTask RemoveAsync(string connectionId, CancellationToken cancellationToken)
    {
        var connectionEntity = await GetEntityOrDefaultAsync(connectionId, cancellationToken);
        if (connectionEntity is null)
        {
            return;
        }

        var tenantKey = connectionEntity.TenantId;
        var normalizedConnectionId = connectionEntity.NormalizedConnectionId;

        // The role assignments at the connection's node are stored under its tenant and removed with it.
        var roleAssignments = await DbContext
            .RoleAssignments.Where(entity =>
                entity.TenantId == tenantKey
                && entity.ResourceType == OpenIdResourceTypes.Connection
                && entity.NormalizedResourceId == normalizedConnectionId
            )
            .ToListAsync(cancellationToken);
        DbContext.RoleAssignments.RemoveRange(roleAssignments);

        // The credentials exist only for the connection, so their rows go with it (ADR-1212).
        DbContext.ConnectionSecrets.RemoveRange(connectionEntity.Secrets);
        var secrets = connectionEntity.Secrets.Select(connectionSecret => connectionSecret.Secret);
        DbContext.Secrets.RemoveRange(secrets);

        DbContext.Connections.Remove(connectionEntity);
    }

    /// <summary>
    /// Creates the row of a secret and the row that relates it to a connection.
    /// </summary>
    /// <param name="connectionEntity">The connection that owns the secret.</param>
    /// <param name="persistedSecret">The secret to map.</param>
    /// <returns>The row that relates the secret to the connection.</returns>
    private ConnectionSecretEntity CreateSecretEntity(
        ConnectionEntity connectionEntity,
        PersistedSecret persistedSecret
    )
    {
        var secretEntity = MapToSecretEntity(persistedSecret);
        return new ConnectionSecretEntity
        {
            Id = NextId(),
            Tenant = connectionEntity.Tenant,
            TenantId = connectionEntity.TenantId,
            NormalizedTenantId = connectionEntity.NormalizedTenantId,
            Connection = connectionEntity,
            ConnectionId = connectionEntity.Id,
            Secret = secretEntity,
            SecretId = secretEntity.Id,
        };
    }

    /// <summary>
    /// Finds the secret of a connection by its identifier.
    /// </summary>
    /// <param name="connectionEntity">The connection that owns the secret.</param>
    /// <param name="secretId">The identifier of the secret.</param>
    /// <returns>The row that relates the secret to the connection, or <see langword="null"/> when the connection holds
    /// no such secret.</returns>
    private static ConnectionSecretEntity? FindSecretOrDefault(
        ConnectionEntity connectionEntity,
        string secretId
    )
    {
        var normalizedSecretId = Normalize(secretId);
        return connectionEntity.Secrets.SingleOrDefault(connectionSecret =>
            connectionSecret.Secret.NormalizedSecretId == normalizedSecretId
        );
    }

    /// <inheritdoc />
    public async ValueTask<PersistedConnectionSecrets?> GetSecretsOrDefaultAsync(
        string connectionId,
        CancellationToken cancellationToken
    )
    {
        var connectionEntity = await GetEntityOrDefaultAsync(connectionId, cancellationToken);
        return connectionEntity is null ? null : MapSecrets(connectionEntity);
    }

    /// <inheritdoc />
    public async ValueTask<PersistedConnectionSecret?> GetSecretOrDefaultAsync(
        string connectionId,
        string secretId,
        CancellationToken cancellationToken
    )
    {
        var normalizedConnectionId = Normalize(connectionId);
        var normalizedSecretId = Normalize(secretId);

        var row = await DbContext
            .ConnectionSecrets.Where(connectionSecret =>
                connectionSecret.Connection.NormalizedConnectionId == normalizedConnectionId
                && connectionSecret.Secret.NormalizedSecretId == normalizedSecretId
            )
            .Select(connectionSecret => new
            {
                connectionSecret.Tenant.TenantId,
                connectionSecret.Connection.ConnectionId,
                connectionSecret.Secret,
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        return new PersistedConnectionSecret
        {
            TenantId = row.TenantId,
            ConnectionId = row.ConnectionId,
            Value = MapToPersistedSecret(row.Secret),
        };
    }

    /// <inheritdoc />
    public async ValueTask<ConnectionSecretsProjection?> GetSecretsProjectionOrDefaultAsync(
        string connectionId,
        CancellationToken cancellationToken
    )
    {
        var normalizedConnectionId = Normalize(connectionId);

        return await DbContext
            .Connections.Where(connection =>
                connection.NormalizedConnectionId == normalizedConnectionId
            )
            .Select(connection => new ConnectionSecretsProjection
            {
                TenantId = connection.Tenant.TenantId,
                ConnectionId = connection.ConnectionId,
                ConcurrencyToken = connection.SecretsConcurrencyToken,
                Secrets = connection
                    .Secrets.Select(connectionSecret => connectionSecret.Secret)
                    .AsQueryable()
                    .OrderBy(secret => secret.Id)
                    .Select(SecretProjections.Metadata)
                    .ToList(),
            })
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<SecretMetadataProjection?> GetSecretProjectionOrDefaultAsync(
        string connectionId,
        string secretId,
        CancellationToken cancellationToken
    )
    {
        var normalizedConnectionId = Normalize(connectionId);
        var normalizedSecretId = Normalize(secretId);

        return await DbContext
            .ConnectionSecrets.Where(connectionSecret =>
                connectionSecret.Connection.NormalizedConnectionId == normalizedConnectionId
                && connectionSecret.Secret.NormalizedSecretId == normalizedSecretId
            )
            .Select(connectionSecret => connectionSecret.Secret)
            .Select(SecretProjections.Metadata)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask AddSecretAsync(
        string connectionId,
        PersistedSecret persistedSecret,
        CancellationToken cancellationToken
    )
    {
        var connectionEntity = await GetEntityAsync(connectionId, cancellationToken);
        if (FindSecretOrDefault(connectionEntity, persistedSecret.SecretId) is not null)
        {
            throw new InvalidOperationException(
                $"A secret with SecretId='{persistedSecret.SecretId}' already exists for the connection with ConnectionId='{connectionId}'."
            );
        }

        // A created secret cannot have a concurrency conflict, so assign its token up front and return it on the DTO;
        // the interceptor leaves a pre-seeded insert token intact (ADR-1012).
        persistedSecret.ConcurrencyToken = NextConcurrencyToken();
        var connectionSecretEntity = CreateSecretEntity(connectionEntity, persistedSecret);
        await DbContext.ConnectionSecrets.AddAsync(connectionSecretEntity, cancellationToken);

        // The connection is tracked; mutating the token marks it Modified via change detection.
        connectionEntity.SecretsConcurrencyToken = NextConcurrencyToken();
    }

    /// <inheritdoc />
    public async ValueTask UpdateSecretAsync(
        string connectionId,
        PersistedSecret persistedSecret,
        CancellationToken cancellationToken
    )
    {
        var connectionEntity = await GetEntityAsync(connectionId, cancellationToken);
        var connectionSecretEntity = FindSecretOrDefault(
            connectionEntity,
            persistedSecret.SecretId
        );
        if (connectionSecretEntity is null)
        {
            throw new InvalidOperationException(
                $"A secret with SecretId='{persistedSecret.SecretId}' was not found for the connection with ConnectionId='{connectionId}'."
            );
        }

        var secretEntity = connectionSecretEntity.Secret;
        if (
            !string.Equals(
                persistedSecret.ConcurrencyToken,
                secretEntity.ConcurrencyToken,
                StringComparison.Ordinal
            )
        )
        {
            throw new StoreConcurrencyException(
                $"The secret with SecretId='{persistedSecret.SecretId}' has been modified by another process. Please reload and try again."
            );
        }

        // Only metadata is mutable; key material is immutable once stored (see ADR-1050). The secret's row-level
        // ConcurrencyToken is regenerated by the interceptor on save (ADR-1012).
        secretEntity.Use = persistedSecret.Use;
        secretEntity.Algorithm = persistedSecret.Algorithm;
        secretEntity.ActivatesWhen = persistedSecret.ActivatesWhen.ToUniversalTime();
        secretEntity.RetiresWhen = persistedSecret.RetiresWhen.ToUniversalTime();
        secretEntity.ExpiresWhen = persistedSecret.ExpiresWhen.ToUniversalTime();

        connectionEntity.SecretsConcurrencyToken = NextConcurrencyToken();
    }

    /// <inheritdoc />
    public async ValueTask<bool> RemoveSecretAsync(
        string connectionId,
        string secretId,
        CancellationToken cancellationToken
    )
    {
        var connectionEntity = await GetEntityAsync(connectionId, cancellationToken);
        var connectionSecretEntity = FindSecretOrDefault(connectionEntity, secretId);
        if (connectionSecretEntity is null)
        {
            return false;
        }

        DbContext.ConnectionSecrets.Remove(connectionSecretEntity);
        DbContext.Secrets.Remove(connectionSecretEntity.Secret);

        // The connection is tracked; mutating the token marks it Modified via change detection.
        connectionEntity.SecretsConcurrencyToken = NextConcurrencyToken();
        return true;
    }
}
