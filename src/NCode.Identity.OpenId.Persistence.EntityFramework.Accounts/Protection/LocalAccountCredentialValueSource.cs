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
    private const int PageSize = 100;

    private const int MaxAttempts = 3;

    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    private IAmbientTenantAccessor AmbientTenantAccessor { get; } = ambientTenantAccessor;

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

    private static OpenIdDbContext GetDbContext(IStoreManager storeManager) =>
        storeManager.GetService(typeof(OpenIdDbContext)) as OpenIdDbContext
        ?? throw new InvalidOperationException(
            "The store manager does not provide an OpenIdDbContext, which the credential value source requires."
        );

    // A row that still holds the prefix names the key until it is rewrapped, so the page follows the surrogate key.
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

    // The prefix only narrows the rows, so the key is confirmed from the envelope itself.
    private bool NamesKey(string? protectedSecret, Guid masterKeyId) =>
        protectedSecret is not null
        && ProtectorProvider.TryReadMasterKeyId(protectedSecret, out var keyId)
        && keyId == masterKeyId;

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
