// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using NCode.Identity.OpenId.Persistence.EntityFramework.Accounts.Entities;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.Protection;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Accounts.Protection;

/// <summary>
/// Finds the secrets of the local-account credentials that master keys protect, so that a rotation rewraps them and a
/// retired master key is destroyed only once no credential names it. A credential belongs to a tenant, so a tenant
/// owner holds credentials and no other owner does. A secret that cannot be rewrapped is counted failed and keeps its
/// key, and the other secrets of its page are written.
/// </summary>
// See ADR-1407 and ADR-1566.
internal sealed class LocalAccountCredentialValueSource(
    IStoreManagerFactory storeManagerFactory,
    IAmbientTenantAccessor ambientTenantAccessor,
    ISecretProtectorProvider protectorProvider
) : IProtectedValueSource
{
    /// <summary>
    /// The number of credentials that a page reads and rewraps at once.
    /// </summary>
    private const int PageSize = 100;

    /// <summary>
    /// The number of times a page is read and rewrapped again after another writer changed one of its rows.
    /// </summary>
    private const int MaxAttempts = 3;

    /// <summary>
    /// Gets the factory that creates the unit of work of each page.
    /// </summary>
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    /// <summary>
    /// Gets the accessor that scopes each page to its tenant.
    /// </summary>
    private IAmbientTenantAccessor AmbientTenantAccessor { get; } = ambientTenantAccessor;

    /// <summary>
    /// Gets the provider of the protectors that rewrap a secret and read the master key its envelope names.
    /// </summary>
    private ISecretProtectorProvider ProtectorProvider { get; } = protectorProvider;

    /// <inheritdoc />
    public async ValueTask<ProtectedValueRewrapResult> RewrapAsync(
        SecretOwner owner,
        IReadOnlySet<Guid> masterKeyIds,
        CancellationToken cancellationToken
    )
    {
        if (owner.TenantId is not { } tenantId || masterKeyIds.Count == 0)
            return ProtectedValueRewrapResult.None;

        var rewrapped = 0;
        var failed = 0;
        foreach (var masterKeyId in masterKeyIds)
        {
            var prefix = ProtectorProvider.GetMasterKeyIdPrefix(masterKeyId);

            Guid? cursor = null;
            do
            {
                (var pageRewrapped, var pageFailed, cursor) = await RewrapPageAsync(
                    owner,
                    tenantId,
                    masterKeyId,
                    prefix,
                    cursor,
                    cancellationToken
                );
                rewrapped += pageRewrapped;
                failed += pageFailed;
            } while (cursor is not null);
        }

        return new ProtectedValueRewrapResult(rewrapped, failed);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlySet<Guid>> FindReferencedAsync(
        SecretOwner owner,
        IReadOnlySet<Guid> masterKeyIds,
        CancellationToken cancellationToken
    )
    {
        var found = new HashSet<Guid>();
        if (owner.TenantId is not { } tenantId || masterKeyIds.Count == 0)
            return found;

        foreach (var masterKeyId in masterKeyIds)
        {
            var prefix = ProtectorProvider.GetMasterKeyIdPrefix(masterKeyId);

            Guid? cursor = null;
            var isFound = false;
            do
            {
                using var tenantScope = AmbientTenantAccessor.BeginScope(tenantId);
                await using var storeManager = await StoreManagerFactory.CreateAsync(
                    cancellationToken
                );
                var dbContext = GetDbContext(storeManager);

                var rows = await GetPageQuery(dbContext, prefix, cursor)
                    .AsNoTracking()
                    .Select(entity => new { entity.Id, entity.ProtectedSecret })
                    .ToListAsync(cancellationToken);

                if (rows.Any(row => NamesKey(row.ProtectedSecret, masterKeyId)))
                {
                    isFound = true;
                    break;
                }

                cursor = rows.Count < PageSize ? null : rows[^1].Id;
            } while (cursor is not null);

            if (isFound)
                found.Add(masterKeyId);
        }

        return found;
    }

    /// <summary>
    /// Gets the database context of the store manager's unit of work.
    /// </summary>
    /// <param name="storeManager">The store manager of the unit of work.</param>
    /// <returns>The database context that holds the credentials.</returns>
    private static OpenIdDbContext GetDbContext(IStoreManager storeManager) =>
        storeManager.GetService(typeof(OpenIdDbContext)) as OpenIdDbContext
        ?? throw new InvalidOperationException(
            "The store manager does not provide an OpenIdDbContext, which the credential value source requires."
        );

    /// <summary>
    /// Gets the query for one page of the credentials whose protected secret still holds a master key's prefix. A row
    /// that still holds the prefix names the key until it is rewrapped, so the page follows the surrogate key.
    /// </summary>
    /// <param name="dbContext">The database context that holds the credentials.</param>
    /// <param name="prefix">The prefix that the master key's envelopes start with.</param>
    /// <param name="cursor">The key that the previous page ended at, or <see langword="null"/> for the first.</param>
    /// <returns>The query for one page of credentials, ordered by key, with their accounts.</returns>
    private static IQueryable<LocalAccountCredentialEntity> GetPageQuery(
        OpenIdDbContext dbContext,
        string prefix,
        Guid? cursor
    )
    {
        var query = dbContext
            .Set<LocalAccountCredentialEntity>()
            .Include(entity => entity.Account)
            .Where(entity =>
                entity.ProtectedSecret != null && entity.ProtectedSecret.StartsWith(prefix)
            );

        if (cursor is { } after)
            query = query.Where(entity => entity.Id.CompareTo(after) > 0);

        return query.OrderBy(entity => entity.Id).Take(PageSize);
    }

    /// <summary>
    /// Determines whether a protected secret's envelope names a master key. The prefix only narrows the rows, so the
    /// key is confirmed from the envelope itself.
    /// </summary>
    /// <param name="protectedSecret">The protected secret, or <see langword="null"/> when there is none.</param>
    /// <param name="masterKeyId">The identifier of the master key.</param>
    /// <returns><see langword="true"/> when the envelope names the key; otherwise, <see langword="false"/>.</returns>
    private bool NamesKey(string? protectedSecret, Guid masterKeyId) =>
        protectedSecret is not null
        && ProtectorProvider.TryReadMasterKeyId(protectedSecret, out var keyId)
        && keyId == masterKeyId;

    /// <summary>
    /// Reads one page of credentials that name a master key, rewraps their secrets and saves the page, reading it again
    /// when another writer changed a row of it.
    /// </summary>
    /// <param name="owner">The owner of the secrets.</param>
    /// <param name="tenantId">The identifier of the tenant whose credentials are rewrapped.</param>
    /// <param name="masterKeyId">The identifier of the master key the secrets name.</param>
    /// <param name="prefix">The prefix that the master key's envelopes start with.</param>
    /// <param name="cursor">
    /// The key of the last credential of the previous page, or <see langword="null"/> for the first page.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// The number of secrets rewrapped, the number that failed and the cursor of the next page, which is
    /// <see langword="null"/> when the page was the last.
    /// </returns>
    private async ValueTask<(int Rewrapped, int Failed, Guid? NextCursor)> RewrapPageAsync(
        SecretOwner owner,
        string tenantId,
        Guid masterKeyId,
        string prefix,
        Guid? cursor,
        CancellationToken cancellationToken
    )
    {
        for (var attempt = 1; ; attempt++)
        {
            // A credential is a row of its tenant, read, rewrapped and saved in the tenant's scope. See ADR-1018.
            using var tenantScope = AmbientTenantAccessor.BeginScope(tenantId);
            await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
            var dbContext = GetDbContext(storeManager);

            var rows = await GetPageQuery(dbContext, prefix, cursor).ToListAsync(cancellationToken);
            var nextCursor = rows.Count < PageSize ? (Guid?)null : rows[^1].Id;

            var matching = rows.Where(row => NamesKey(row.ProtectedSecret, masterKeyId)).ToList();
            if (matching.Count == 0)
                return (0, 0, nextCursor);

            var rewrapped = 0;
            var failed = 0;
            try
            {
                // One protector per page, which loads the retired key that the secrets name.
                var envelopes = matching
                    .Select(row => row.ProtectedSecret ?? string.Empty)
                    .ToList();
                var protector = await ProtectorProvider.GetProtectorAsync(
                    owner,
                    envelopes,
                    cancellationToken
                );

                foreach (var row in matching)
                {
                    try
                    {
                        var envelope = row.ProtectedSecret ?? string.Empty;
                        var context = SecretProtectionContext.ForAccountCredential(
                            row.Account.LocalAccountId,
                            row.Kind,
                            row.CredentialId
                        );
                        row.ProtectedSecret = protector.RewrapToString(envelope, context);
                        rewrapped++;
                    }
                    catch (CryptographicException)
                    {
                        failed++;
                    }
                }

                await storeManager.SaveChangesAsync(cancellationToken);
            }
            catch (StoreConcurrencyException) when (attempt < MaxAttempts)
            {
                continue;
            }
            catch (StoreConcurrencyException)
            {
                return (0, matching.Count, nextCursor);
            }
            catch (CryptographicException)
            {
                // A master key that a secret names is gone, so none of the page can be read.
                return (0, matching.Count, nextCursor);
            }

            return (rewrapped, failed, nextCursor);
        }
    }
}
