// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using NCode.Identity.OpenId.Persistence.EntityFramework.Core.Entities;
using NCode.Identity.OpenId.Persistence.EntityFramework.Stores;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Core.Stores;

/// <summary>
/// Extends the reusable framework <see cref="BaseStore{TItem,TEntity}"/> with the core OpenID schema helpers that
/// depend on concrete core entities: resolving the owning <see cref="TenantEntity"/>, mapping secrets, loading what a
/// tracked entity lacks and paging projections. These live in the core slice (not the framework) so the framework stays
/// free of any domain entity.
/// </summary>
/// <typeparam name="TItem">The type of the persisted item, also known as a <c>Data Transfer Object</c> (DTO), which
/// represents the data contract used outside the persistence layer.</typeparam>
/// <typeparam name="TEntity">The type of the corresponding Entity Framework entity used for database
/// operations.</typeparam>
internal abstract class CoreBaseStore<TItem, TEntity> : BaseStore<TItem, TEntity>
    where TItem : class
    where TEntity : class
{
    #region Tenant

    /// <summary>
    /// Attempts to retrieve a <see cref="TenantEntity"/> instance from the store using the specified identifier.
    /// </summary>
    /// <param name="tenantId">The identifier of the OpenId Tenant.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="TenantEntity"/> if found; otherwise <c>null</c>.</returns>
    protected async ValueTask<TenantEntity?> GetTenantEntityOrDefaultAsync(
        string? tenantId,
        CancellationToken cancellationToken
    )
    {
        var normalizedTenantId = Normalize(tenantId);
        return await DbContext
            .Set<TenantEntity>()
            .Where(tenant => tenant.NormalizedTenantId == normalizedTenantId)
            .Include(tenant => tenant.Secrets)
                .ThenInclude(tenantSecret => tenantSecret.Secret)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Attempts to retrieve a <see cref="TenantEntity"/> instance from the store using any object that supports the
    /// <see cref="ISupportTenantId"/> abstraction.
    /// </summary>
    /// <param name="supportTenantId">An object that supports a tenant identifier.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="TenantEntity"/> if found; otherwise <c>null</c>.</returns>
    protected async ValueTask<TenantEntity?> GetTenantEntityOrDefaultAsync(
        ISupportTenantId supportTenantId,
        CancellationToken cancellationToken
    )
    {
        return await GetTenantEntityOrDefaultAsync(supportTenantId.TenantId, cancellationToken);
    }

    /// <summary>
    /// Gets a <see cref="TenantEntity"/> instance from the store using any object that supports the
    /// <see cref="ISupportTenantId"/> abstraction.
    /// </summary>
    /// <param name="supportTenantId">An object that supports a tenant identifier.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="TenantEntity"/> if found; otherwise throws an <see cref="InvalidOperationException"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the <see cref="TenantEntity"/> is not found.</exception>
    protected async ValueTask<TenantEntity> GetTenantEntityAsync(
        ISupportTenantId supportTenantId,
        CancellationToken cancellationToken
    )
    {
        return await GetTenantEntityAsync(supportTenantId.TenantId, cancellationToken);
    }

    /// <summary>
    /// Gets a <see cref="TenantEntity"/> instance from the store with the specified identifier.
    /// </summary>
    /// <param name="tenantId">The identifier of the OpenId Tenant.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="TenantEntity"/> if found; otherwise throws an <see cref="InvalidOperationException"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the <see cref="TenantEntity"/> is not found.</exception>
    protected async ValueTask<TenantEntity> GetTenantEntityAsync(
        string? tenantId,
        CancellationToken cancellationToken
    )
    {
        var tenantEntity = await GetTenantEntityOrDefaultAsync(tenantId, cancellationToken);
        return tenantEntity
            ?? throw new InvalidOperationException(
                $"An OpenId Tenant with '{tenantId}' was not found."
            );
    }

    #endregion

    #region Secret

    /// <summary>
    /// Maps a <see cref="PersistedSecret"/> DTO to its corresponding <see cref="SecretEntity"/>.
    /// </summary>
    /// <param name="secret">The <see cref="PersistedSecret"/> DTO to map.</param>
    /// <returns>The newly mapped <see cref="SecretEntity"/> entity.</returns>
    protected SecretEntity MapToSecretEntity(PersistedSecret secret) =>
        new()
        {
            Id = NextId(),
            SecretId = secret.SecretId,
            NormalizedSecretId = Normalize(secret.SecretId),
            KeyId = secret.KeyId,
            ConcurrencyToken = secret.ConcurrencyToken,
            Use = secret.Use,
            Algorithm = secret.Algorithm,
            CreatedWhen = secret.CreatedWhen.ToUniversalTime(),
            ActivatesWhen = secret.ActivatesWhen.ToUniversalTime(),
            RetiresWhen = secret.RetiresWhen.ToUniversalTime(),
            ExpiresWhen = secret.ExpiresWhen.ToUniversalTime(),
            SecretType = secret.SecretType,
            SecretEncoding = secret.SecretEncoding,
            Origin = secret.Origin,
            ManagedBy = secret.ManagedBy,
            KeySizeBits = secret.KeySizeBits,
            EncodedValue = secret.EncodedValue,
            PublicKey = secret.PublicKey,
        };

    /// <summary>
    /// Maps a <see cref="SecretEntity"/> to its corresponding <see cref="PersistedSecret"/> DTO.
    /// </summary>
    /// <param name="secret">The <see cref="SecretEntity"/> entity to map.</param>
    /// <returns>The newly mapped <see cref="PersistedSecret"/> DTO.</returns>
    protected static PersistedSecret MapToPersistedSecret(SecretEntity secret) =>
        new()
        {
            SecretId = secret.SecretId,
            KeyId = secret.KeyId,
            ConcurrencyToken = secret.ConcurrencyToken,
            Use = secret.Use,
            Algorithm = secret.Algorithm,
            CreatedWhen = secret.CreatedWhen,
            ActivatesWhen = secret.ActivatesWhen,
            RetiresWhen = secret.RetiresWhen,
            ExpiresWhen = secret.ExpiresWhen,
            SecretType = secret.SecretType,
            SecretEncoding = secret.SecretEncoding,
            Origin = secret.Origin,
            ManagedBy = secret.ManagedBy,
            KeySizeBits = secret.KeySizeBits,
            EncodedValue = secret.EncodedValue,
            PublicKey = secret.PublicKey,
        };

    /// <summary>
    /// Maps a <see cref="SecretEntity"/> to its corresponding <see cref="PersistedSecret"/> DTO.
    /// </summary>
    /// <param name="parent">An object that contains a secret.</param>
    /// <returns>The newly mapped <see cref="PersistedSecret"/> DTO.</returns>
    protected static PersistedSecret MapToPersistedSecret(ISupportSecretEntity parent) =>
        MapToPersistedSecret(parent.Secret);

    /// <summary>
    /// Maps a collection of <see cref="SecretEntity"/> instances to their corresponding collection of
    /// <see cref="PersistedSecret"/> DTOs.
    /// </summary>
    /// <param name="collection">The collection of <see cref="SecretEntity"/> instances to map.</param>
    /// <returns>The newly mapped collection of <see cref="PersistedSecret"/> DTOs.</returns>
    protected static IReadOnlyCollection<PersistedSecret> MapToPersistedSecrets(
        IEnumerable<ISupportSecretEntity> collection
    ) => collection.Select(MapToPersistedSecret).ToList();

    #endregion

    #region Tracked Entity

    /// <summary>
    /// Loads a reference that a tracked entity lacks. The stores of one unit of work share its change tracker, so an
    /// entity that another store tracked for a row of its own lacks the navigations that store did not read. An entity
    /// added in the unit of work has only what it holds, so nothing is loaded for it.
    /// </summary>
    /// <typeparam name="TReference">The type of the referenced entity.</typeparam>
    /// <param name="entity">The tracked entity.</param>
    /// <param name="navigation">The navigation property of the reference.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    protected async ValueTask LoadReferenceAsync<TReference>(
        TEntity entity,
        Expression<Func<TEntity, TReference?>> navigation,
        CancellationToken cancellationToken
    )
        where TReference : class
    {
        var entry = DbContext.Entry(entity);
        var reference = entry.Reference(navigation);
        if (
            entry.State is EntityState.Added
            || reference.IsLoaded
            || reference.CurrentValue is not null
        )
        {
            return;
        }

        await reference.LoadAsync(cancellationToken);
    }

    /// <summary>
    /// Loads a collection that a tracked entity lacks. An entity added in the unit of work has only what it holds, so
    /// nothing is loaded for it.
    /// </summary>
    /// <typeparam name="TElement">The type of the collection's entities.</typeparam>
    /// <param name="entity">The tracked entity.</param>
    /// <param name="navigation">The navigation property of the collection.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    protected async ValueTask LoadCollectionAsync<TElement>(
        TEntity entity,
        Expression<Func<TEntity, IEnumerable<TElement>>> navigation,
        CancellationToken cancellationToken
    )
        where TElement : class
    {
        var entry = DbContext.Entry(entity);
        var collection = entry.Collection(navigation);
        if (entry.State is EntityState.Added || collection.IsLoaded)
        {
            return;
        }

        await collection.LoadAsync(cancellationToken);
    }

    /// <summary>
    /// Loads the secrets that a tracked entity lacks, each with its <see cref="SecretEntity"/>. An entity added in the
    /// unit of work has only the secrets it holds, so nothing is loaded for it.
    /// </summary>
    /// <typeparam name="TOwnedSecret">The type of the entities that join the entity to its secrets.</typeparam>
    /// <param name="entity">The tracked entity.</param>
    /// <param name="navigation">The navigation property of the secrets.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    protected async ValueTask LoadSecretsAsync<TOwnedSecret>(
        TEntity entity,
        Expression<Func<TEntity, IEnumerable<TOwnedSecret>>> navigation,
        CancellationToken cancellationToken
    )
        where TOwnedSecret : class, ISupportSecretEntity
    {
        var entry = DbContext.Entry(entity);
        var collection = entry.Collection(navigation);
        if (entry.State is EntityState.Added || collection.IsLoaded)
        {
            return;
        }

        await collection
            .Query()
            .Include(ownedSecret => ownedSecret.Secret)
            .LoadAsync(cancellationToken);
        collection.IsLoaded = true;
    }

    #endregion

    #region Projection

    /// <summary>
    /// Gets a single page of projections ordered by the surrogate key of their entities, using keyset (cursor)
    /// pagination. The query reads only the columns the rows select.
    /// </summary>
    /// <typeparam name="TProjection">The type of the projection.</typeparam>
    /// <param name="rows">The query that selects the rows to page through.</param>
    /// <param name="page">The <see cref="PageRequest"/> describing the pagination window (cursor and limit).</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the page and the
    /// cursor for the next page.</returns>
    protected async ValueTask<PagedResult<TProjection>> GetProjectionPageAsync<TProjection>(
        IQueryable<ProjectionRow<TProjection>> rows,
        PageRequest page,
        CancellationToken cancellationToken
    )
        where TProjection : class
    {
        if (DecodeCursor(page.Cursor) is { } afterId)
        {
            rows = rows.Where(row => row.Id > afterId);
        }

        // Fetch one extra row so a full page signals that another page exists.
        var fetched = await rows.OrderBy(row => row.Id)
            .Take(page.Limit + 1)
            .ToListAsync(cancellationToken);

        var hasMore = fetched.Count > page.Limit;
        var count = hasMore ? page.Limit : fetched.Count;
        var items = new List<TProjection>(count);
        for (var index = 0; index < count; index++)
        {
            items.Add(fetched[index].Projection);
        }

        var nextCursor = hasMore ? EncodeCursor(fetched[page.Limit - 1].Id) : null;

        return new PagedResult<TProjection> { Items = items, NextCursor = nextCursor };
    }

    #endregion
}
