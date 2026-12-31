// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using NCode.Identity.OpenId.Accounts.Credentials;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Persistence.EntityFramework.Accounts.Entities;
using NCode.Identity.OpenId.Persistence.EntityFramework.Core.Entities;
using NCode.Identity.OpenId.Persistence.EntityFramework.Stores;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.Protection;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Accounts.Stores;

/// <summary>
/// Provides the generic Entity Framework Core implementation of <see cref="ILocalAccountStore"/> and
/// <see cref="ILocalAccountTransferStore"/> over the shared <see cref="OpenIdDbContext"/>, reusing the framework store
/// base for id/concurrency generation and normalization. Credential handling is owned here: it hashes and verifies
/// passwords through the pluggable <see cref="IPasswordHasher"/> and keeps the hash a store-internal detail that never
/// leaves on the <see cref="PersistedLocalAccount"/> contract. An identifier that no account of the connection has, and
/// an account without a password, are verified against the hasher's dummy hash, so a wrong password takes as long
/// either way. Every account belongs to one connection, whose user names and email addresses are unique within it.
/// </summary>
internal sealed class LocalAccountStore(
    IStoreProvider storeProvider,
    ISurrogateKeyGenerator keyGenerator,
    IPageCursorProtector cursorProtector,
    IPasswordHasher passwordHasher,
    ISecretProtectorProvider protectorProvider,
    OpenIdDbContext openIdDbContext
)
    : BaseStore<PersistedLocalAccount, LocalAccountEntity>,
        ILocalAccountStore,
        ILocalAccountTransferStore,
        ILocalAccountCredentialStore
{
    private static string NextSecurityStamp() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// Maps an account entity and its credentials to a transfer record.
    /// </summary>
    /// <param name="entity">The account entity, with its claims loaded.</param>
    /// <param name="credentials">The transfer records of the account's credentials.</param>
    /// <returns>The transfer record.</returns>
    // The store keeps no lockout counter, so a disabled account is the account locked out for good.
    private static LocalAccountTransferRecord MapToTransferRecord(
        LocalAccountEntity entity,
        IReadOnlyList<LocalAccountCredentialTransferRecord> credentials
    ) =>
        new()
        {
            LocalAccountId = entity.LocalAccountId,
            UserName = entity.UserName,
            DisplayName = entity.DisplayName,
            NormalizedUserName = entity.NormalizedUserName,
            Email = entity.Email,
            NormalizedEmail = entity.NormalizedEmail,
            EmailVerified = entity.EmailVerified,
            PasswordHash = entity.PasswordHash,
            SecurityStamp = entity.SecurityStamp,
            IsEnabled = entity.IsEnabled,
            LockoutEnabled = !entity.IsEnabled,
            LockoutEnd = entity.IsEnabled ? null : DateTimeOffset.MaxValue,
            AccessFailedCount = 0,
            Claims = entity
                .Claims.Select(claim => new PersistedLocalAccountClaim
                {
                    Type = claim.Type,
                    Value = claim.Value,
                })
                .ToList(),
            Credentials = credentials,
        };

    private static PersistedLocalAccount MapFromEntity(LocalAccountEntity entity) =>
        new()
        {
            TenantId = entity.Tenant.TenantId,
            ConnectionId = entity.Connection.ConnectionId,
            LocalAccountId = entity.LocalAccountId,
            UserName = entity.UserName,
            DisplayName = entity.DisplayName,
            Email = entity.Email,
            EmailVerified = entity.EmailVerified,
            SecurityStamp = entity.SecurityStamp,
            IsEnabled = entity.IsEnabled,
            Claims = entity
                .Claims.Select(claim => new PersistedLocalAccountClaim
                {
                    Type = claim.Type,
                    Value = claim.Value,
                })
                .ToList(),
            ConcurrencyToken = entity.ConcurrencyToken,
        };

    /// <inheritdoc />
    protected override IStoreProvider StoreProvider { get; } = storeProvider;

    /// <inheritdoc />
    protected override ISurrogateKeyGenerator KeyGenerator { get; } = keyGenerator;

    /// <inheritdoc />
    protected override IPageCursorProtector CursorProtector { get; } = cursorProtector;

    /// <inheritdoc />
    protected override OpenIdDbContext DbContext { get; } = openIdDbContext;

    private IPasswordHasher PasswordHasher { get; } = passwordHasher;

    /// <summary>
    /// Gets the provider of the protectors that protect the secrets of credentials.
    /// </summary>
    private ISecretProtectorProvider ProtectorProvider { get; } = protectorProvider;

    private DbSet<LocalAccountEntity> Accounts => DbContext.Set<LocalAccountEntity>();

    /// <inheritdoc />
    protected override ValueTask<PersistedLocalAccount> MapFromEntityAsync(
        LocalAccountEntity entity,
        CancellationToken cancellationToken
    )
    {
        var persisted = MapFromEntity(entity);
        return ValueTask.FromResult(persisted);
    }

    /// <inheritdoc />
    protected override async ValueTask<LocalAccountEntity?> GetEntityOrDefaultAsync(
        Expression<Func<LocalAccountEntity, bool>> predicate,
        CancellationToken cancellationToken
    ) =>
        await Accounts
            .Include(entity => entity.Tenant)
            .Include(entity => entity.Connection)
            .Include(entity => entity.Claims)
            .FirstOrDefaultAsync(predicate, cancellationToken);

    /// <inheritdoc />
    protected override async ValueTask<IReadOnlyList<LocalAccountEntity>> GetEntityPageAsync(
        Guid? afterId,
        int take,
        CancellationToken cancellationToken
    )
    {
        var query = Accounts
            .Include(entity => entity.Tenant)
            .Include(entity => entity.Connection)
            .Include(entity => entity.Claims)
            .AsQueryable();

        if (afterId is { } id)
        {
            query = query.Where(entity => entity.Id > id);
        }

        return await query.OrderBy(entity => entity.Id).Take(take).ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    protected override Guid GetSortKey(LocalAccountEntity entity) => entity.Id;

    /// <inheritdoc />
    public async ValueTask AddAsync(
        PersistedLocalAccount account,
        ReadOnlyMemory<byte>? password,
        CancellationToken cancellationToken
    )
    {
        account.ConcurrencyToken = NextConcurrencyToken();

        var tenantEntity = await GetTenantEntityAsync(account.TenantId, cancellationToken);
        var connectionEntity = await GetTenantConnectionAsync(
            tenantEntity,
            account.ConnectionId,
            cancellationToken
        );
        var normalizedLocalAccountId = Normalize(account.LocalAccountId);
        var normalizedUserName = Normalize(account.UserName);
        var normalizedEmail = Normalize(account.Email);

        var entity = new LocalAccountEntity
        {
            Id = NextId(),
            TenantId = tenantEntity.Id,
            NormalizedTenantId = tenantEntity.NormalizedTenantId,
            Tenant = tenantEntity,
            ConnectionId = connectionEntity.Id,
            Connection = connectionEntity,
            LocalAccountId = account.LocalAccountId,
            NormalizedLocalAccountId = normalizedLocalAccountId,
            UserName = account.UserName,
            DisplayName = account.DisplayName,
            NormalizedUserName = normalizedUserName,
            Email = account.Email,
            NormalizedEmail = normalizedEmail,
            EmailVerified = account.EmailVerified,
            PasswordHash = password is { } value ? PasswordHasher.HashPassword(value.Span) : null,
            SecurityStamp = NextSecurityStamp(),
            IsEnabled = account.IsEnabled,
            ConcurrencyToken = account.ConcurrencyToken,
        };

        foreach (var claim in account.Claims)
        {
            var claimEntity = new LocalAccountClaimEntity
            {
                Id = NextId(),
                TenantId = tenantEntity.Id,
                NormalizedTenantId = tenantEntity.NormalizedTenantId,
                Tenant = tenantEntity,
                Type = claim.Type,
                Value = claim.Value,
            };
            entity.Claims.Add(claimEntity);
        }

        await Accounts.AddAsync(entity, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask UpdateAsync(
        PersistedLocalAccount account,
        CancellationToken cancellationToken
    )
    {
        var entity = await GetEntityByIdAsync(account.LocalAccountId, cancellationToken);

        entity.UserName = account.UserName;
        entity.DisplayName = account.DisplayName;
        entity.NormalizedUserName = Normalize(account.UserName);
        entity.Email = account.Email;
        entity.NormalizedEmail = Normalize(account.Email);
        entity.EmailVerified = account.EmailVerified;
        entity.IsEnabled = account.IsEnabled;
    }

    /// <inheritdoc />
    public async ValueTask SetPasswordAsync(
        string localAccountId,
        ReadOnlyMemory<byte> password,
        CancellationToken cancellationToken
    )
    {
        var entity = await GetEntityByIdAsync(localAccountId, cancellationToken);

        entity.PasswordHash = PasswordHasher.HashPassword(password.Span);
        // Rotating the security stamp invalidates outstanding sessions and tokens issued before the reset.
        entity.SecurityStamp = NextSecurityStamp();
    }

    /// <inheritdoc />
    public async ValueTask<LocalAccountVerificationResult> VerifyCredentialAsync(
        LocalAccountSignInIdentifier identifier,
        ReadOnlyMemory<byte> password,
        Func<string, CancellationToken, ValueTask<bool>> isRefusedAsync,
        CancellationToken cancellationToken
    )
    {
        var connectionEntity = await GetConnectionOrDefaultAsync(
            identifier.ConnectionId,
            cancellationToken
        );
        var entity = connectionEntity is null
            ? null
            : await GetEntityByIdentifierOrDefaultAsync(
                connectionEntity,
                identifier,
                cancellationToken
            );
        // The limit counts the account the store found, or the identifier the end user submitted, and a refused
        // password is verified against the dummy hash, so a refusal costs what a wrong password costs. See ADR-1237.
        var accountKey = entity is null
            ? LocalAccountAttemptKeys.ForIdentifier(
                identifier.UserName ?? identifier.Email ?? string.Empty
            )
            : LocalAccountAttemptKeys.ForAccount(entity.LocalAccountId);
        var isRefused = await isRefusedAsync(accountKey, cancellationToken);
        // A disabled account's credential is verified too, so the sign-in can tell the end user why it is refused.
        // See ADR-1229.
        var passwordHash =
            !isRefused && entity?.PasswordHash is { Length: > 0 } storedHash ? storedHash : null;
        // An unknown identifier and an account without a password are verified against the dummy hash, so a wrong
        // password takes as long whether or not an account matches. See ADR-1239.
        var verifiedHash = passwordHash ?? PasswordHasher.DummyPasswordHash;
        var result = PasswordHasher.VerifyHashedPassword(verifiedHash, password.Span);
        if (entity is null || passwordHash is null || result == PasswordVerificationResult.Failed)
        {
            return new LocalAccountVerificationResult
            {
                AccountKey = accountKey,
                IsRefused = isRefused,
            };
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            // Transparently upgrade the stored hash to the current parameters without changing the credential.
            entity.PasswordHash = PasswordHasher.HashPassword(password.Span);
        }

        return new LocalAccountVerificationResult
        {
            AccountKey = accountKey,
            Account = MapFromEntity(entity),
        };
    }

    /// <inheritdoc />
    public ValueTask<PersistedLocalAccount?> GetByIdOrDefaultAsync(
        string localAccountId,
        CancellationToken cancellationToken
    )
    {
        var normalizedLocalAccountId = Normalize(localAccountId);
        return GetOrDefaultAsync(
            entity => entity.NormalizedLocalAccountId == normalizedLocalAccountId,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async ValueTask<PersistedLocalAccount?> GetByUserNameOrDefaultAsync(
        string connectionId,
        string userName,
        CancellationToken cancellationToken
    )
    {
        var connectionEntity = await GetConnectionOrDefaultAsync(connectionId, cancellationToken);
        if (connectionEntity is null)
        {
            return null;
        }

        var entity = await GetEntityByUserNameOrDefaultAsync(
            connectionEntity,
            userName,
            cancellationToken
        );
        return entity is null ? null : MapFromEntity(entity);
    }

    /// <inheritdoc />
    public async ValueTask<PersistedLocalAccount?> GetByEmailOrDefaultAsync(
        string connectionId,
        string email,
        CancellationToken cancellationToken
    )
    {
        var connectionEntity = await GetConnectionOrDefaultAsync(connectionId, cancellationToken);
        if (connectionEntity is null)
        {
            return null;
        }

        var entity = await GetEntityByEmailOrDefaultAsync(
            connectionEntity,
            email,
            cancellationToken
        );
        return entity is null ? null : MapFromEntity(entity);
    }

    /// <inheritdoc />
    public async ValueTask<PagedResult<PersistedLocalAccount>> GetPageAsync(
        string connectionId,
        PageRequest page,
        CancellationToken cancellationToken
    )
    {
        var connectionEntity = await GetConnectionOrDefaultAsync(connectionId, cancellationToken);
        if (connectionEntity is null)
        {
            return new PagedResult<PersistedLocalAccount> { Items = [], NextCursor = null };
        }

        var afterId = DecodeCursor(page.Cursor);
        var connectionKey = connectionEntity.Id;
        var query = Accounts
            .Include(entity => entity.Tenant)
            .Include(entity => entity.Connection)
            .Include(entity => entity.Claims)
            .Where(entity => entity.ConnectionId == connectionKey);

        if (afterId is { } id)
        {
            query = query.Where(entity => entity.Id > id);
        }

        // Fetch one extra row so a full page signals that another page exists.
        var entities = await query
            .OrderBy(entity => entity.Id)
            .Take(page.Limit + 1)
            .ToListAsync(cancellationToken);

        return await BuildPageAsync(entities, page.Limit, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<LocalAccountNameProjection>> GetNamesByIdsAsync(
        IReadOnlyCollection<string> localAccountIds,
        CancellationToken cancellationToken
    )
    {
        if (localAccountIds.Count == 0)
        {
            return [];
        }

        var normalizedIds = new List<string>(localAccountIds.Count);
        foreach (var localAccountId in localAccountIds)
        {
            var normalizedId = Normalize(localAccountId);
            normalizedIds.Add(normalizedId);
        }

        return await Accounts
            .Where(entity => normalizedIds.Contains(entity.NormalizedLocalAccountId))
            .Select(entity => new LocalAccountNameProjection
            {
                LocalAccountId = entity.LocalAccountId,
                ConnectionId = entity.Connection.ConnectionId,
                UserName = entity.UserName,
                DisplayName = entity.DisplayName,
            })
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<LocalAccountNameProjection>> GetNamesByUserNamesAsync(
        string connectionId,
        IReadOnlyCollection<string> userNames,
        CancellationToken cancellationToken
    )
    {
        if (userNames.Count == 0)
        {
            return [];
        }

        var connectionEntity = await GetConnectionOrDefaultAsync(connectionId, cancellationToken);
        if (connectionEntity is null)
        {
            return [];
        }

        var normalizedUserNames = new List<string>(userNames.Count);
        foreach (var userName in userNames)
        {
            var normalizedUserName = Normalize(userName);
            normalizedUserNames.Add(normalizedUserName);
        }

        var connectionKey = connectionEntity.Id;
        return await Accounts
            .Where(entity =>
                entity.ConnectionId == connectionKey
                && entity.NormalizedUserName != null
                && normalizedUserNames.Contains(entity.NormalizedUserName)
            )
            .Select(entity => new LocalAccountNameProjection
            {
                LocalAccountId = entity.LocalAccountId,
                ConnectionId = entity.Connection.ConnectionId,
                UserName = entity.UserName,
                DisplayName = entity.DisplayName,
            })
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask RemoveAsync(string localAccountId, CancellationToken cancellationToken)
    {
        var entity = await GetEntityByIdOrDefaultAsync(localAccountId, cancellationToken);
        if (entity is null)
        {
            return;
        }

        var accountKey = entity.Id;
        var credentials = await Credentials
            .Where(credential => credential.LocalAccountId == accountKey)
            .ToListAsync(cancellationToken);

        Credentials.RemoveRange(credentials);
        DbContext.Set<LocalAccountClaimEntity>().RemoveRange(entity.Claims);
        Accounts.Remove(entity);
    }

    /// <inheritdoc />
    public async ValueTask ReplaceClaimsAsync(
        string localAccountId,
        IReadOnlyList<PersistedLocalAccountClaim> claims,
        CancellationToken cancellationToken
    )
    {
        var entity = await GetEntityByIdAsync(localAccountId, cancellationToken);

        DbContext.Set<LocalAccountClaimEntity>().RemoveRange(entity.Claims);
        entity.Claims.Clear();

        foreach (var claim in claims)
        {
            var claimEntity = new LocalAccountClaimEntity
            {
                Id = NextId(),
                TenantId = entity.TenantId,
                NormalizedTenantId = entity.NormalizedTenantId,
                Tenant = entity.Tenant,
                Type = claim.Type,
                Value = claim.Value,
            };
            entity.Claims.Add(claimEntity);
        }

        // Touch the account row so its concurrency token bumps (the claims collection change alone would not mark it).
        entity.ConcurrencyToken = NextConcurrencyToken();
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<LocalAccountTransferRecord>> ExportAsync(
        string connectionId,
        CancellationToken cancellationToken
    )
    {
        var connectionEntity = await GetConnectionOrDefaultAsync(connectionId, cancellationToken);
        if (connectionEntity is null)
        {
            return [];
        }

        var connectionKey = connectionEntity.Id;
        var entities = await Accounts
            .Include(entity => entity.Claims)
            .Where(entity => entity.ConnectionId == connectionKey)
            .OrderBy(entity => entity.Id)
            .ToListAsync(cancellationToken);

        var credentialEntities = await Credentials
            .Where(entity => entity.Account.ConnectionId == connectionKey)
            .OrderBy(entity => entity.CreatedWhen)
            .ThenBy(entity => entity.CredentialId)
            .ToListAsync(cancellationToken);
        var credentialsByAccount = credentialEntities.ToLookup(entity => entity.LocalAccountId);

        return entities
            .Select(entity =>
            {
                var accountCredentials = credentialsByAccount[entity.Id]
                    .Select(credential =>
                        MapToCredentialTransferRecord(credential, entity.LocalAccountId)
                    )
                    .ToList();
                return MapToTransferRecord(entity, accountCredentials);
            })
            .ToList();
    }

    /// <inheritdoc />
    public async ValueTask ImportAsync(
        string connectionId,
        IReadOnlyList<LocalAccountTransferRecord> records,
        CancellationToken cancellationToken
    )
    {
        if (records.Count == 0)
        {
            return;
        }

        var tenantId =
            DbContext.NormalizedAmbientTenantId
            ?? throw new InvalidOperationException(
                "Local accounts cannot be imported without a tenant scope. Open a tenant scope with IAmbientTenantAccessor.BeginScope."
            );
        var tenantEntity = await GetTenantEntityAsync(tenantId, cancellationToken);
        var connectionEntity = await GetTenantConnectionAsync(
            tenantEntity,
            connectionId,
            cancellationToken
        );

        foreach (var record in records)
        {
            // Another store's export carries its own normalized forms, so this store derives them, as AddAsync does.
            var normalizedLocalAccountId = Normalize(record.LocalAccountId);
            var normalizedUserName = Normalize(record.UserName);
            var normalizedEmail = Normalize(record.Email);
            var entity = new LocalAccountEntity
            {
                Id = NextId(),
                TenantId = tenantEntity.Id,
                NormalizedTenantId = tenantEntity.NormalizedTenantId,
                Tenant = tenantEntity,
                ConnectionId = connectionEntity.Id,
                Connection = connectionEntity,
                LocalAccountId = record.LocalAccountId,
                NormalizedLocalAccountId = normalizedLocalAccountId,
                UserName = record.UserName,
                DisplayName = record.DisplayName,
                NormalizedUserName = normalizedUserName,
                Email = record.Email,
                NormalizedEmail = normalizedEmail,
                EmailVerified = record.EmailVerified,
                PasswordHash = record.PasswordHash,
                SecurityStamp = record.SecurityStamp,
                IsEnabled = record.IsEnabled,
                ConcurrencyToken = NextConcurrencyToken(),
            };

            foreach (var claim in record.Claims)
            {
                var claimEntity = new LocalAccountClaimEntity
                {
                    Id = NextId(),
                    TenantId = tenantEntity.Id,
                    NormalizedTenantId = tenantEntity.NormalizedTenantId,
                    Tenant = tenantEntity,
                    Type = claim.Type,
                    Value = claim.Value,
                };
                entity.Claims.Add(claimEntity);
            }

            await Accounts.AddAsync(entity, cancellationToken);

            foreach (var credential in record.Credentials)
            {
                var credentialEntity = new LocalAccountCredentialEntity
                {
                    Id = NextId(),
                    TenantId = tenantEntity.Id,
                    NormalizedTenantId = tenantEntity.NormalizedTenantId,
                    Tenant = tenantEntity,
                    LocalAccountId = entity.Id,
                    Account = entity,
                    CredentialId = credential.CredentialId,
                    NormalizedCredentialId = Normalize(credential.CredentialId),
                    Kind = credential.Kind,
                    Name = credential.Name,
                    ExternalId = credential.ExternalId,
                    CreatedWhen = credential.CreatedWhen,
                    LastUsedWhen = credential.LastUsedWhen,
                    FailureCount = credential.FailureCount,
                    DataJson = credential.Data,
                    ProtectedSecret = credential.ProtectedSecret,
                    ConcurrencyToken = NextConcurrencyToken(),
                };
                await Credentials.AddAsync(credentialEntity, cancellationToken);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask RemoveAllAsync(string connectionId, CancellationToken cancellationToken)
    {
        var connectionEntity = await GetConnectionOrDefaultAsync(connectionId, cancellationToken);
        if (connectionEntity is null)
        {
            return;
        }

        var connectionKey = connectionEntity.Id;
        var entities = await Accounts
            .Include(entity => entity.Claims)
            .Where(entity => entity.ConnectionId == connectionKey)
            .ToListAsync(cancellationToken);

        var accountKeys = entities.Select(entity => entity.Id).ToList();
        var credentials = await Credentials
            .Where(credential => accountKeys.Contains(credential.LocalAccountId))
            .ToListAsync(cancellationToken);

        Credentials.RemoveRange(credentials);
        foreach (var entity in entities)
        {
            DbContext.Set<LocalAccountClaimEntity>().RemoveRange(entity.Claims);
        }

        Accounts.RemoveRange(entities);
    }

    /// <summary>
    /// Gets the set of credential entities.
    /// </summary>
    private DbSet<LocalAccountCredentialEntity> Credentials =>
        DbContext.Set<LocalAccountCredentialEntity>();

    /// <summary>
    /// Maps a credential entity to its persisted form. The entity needs its <c>Tenant</c> and <c>Account</c>
    /// navigations loaded.
    /// </summary>
    /// <param name="entity">The credential entity.</param>
    /// <returns>The persisted credential.</returns>
    private static PersistedLocalAccountCredential MapFromCredentialEntity(
        LocalAccountCredentialEntity entity
    ) =>
        new()
        {
            TenantId = entity.Tenant.TenantId,
            LocalAccountId = entity.Account.LocalAccountId,
            CredentialId = entity.CredentialId,
            Kind = entity.Kind,
            Name = entity.Name,
            ExternalId = entity.ExternalId,
            CreatedWhen = entity.CreatedWhen,
            LastUsedWhen = entity.LastUsedWhen,
            FailureCount = entity.FailureCount,
            Data = entity.DataJson,
            HasSecret = entity.ProtectedSecret is not null,
            ConcurrencyToken = entity.ConcurrencyToken,
        };

    /// <summary>
    /// Projects a credential's metadata from the database, leaving the protected secret's envelope unread.
    /// </summary>
    private static Expression<
        Func<LocalAccountCredentialEntity, PersistedLocalAccountCredential>
    > CredentialMetadata =>
        entity => new PersistedLocalAccountCredential
        {
            TenantId = entity.Tenant.TenantId,
            LocalAccountId = entity.Account.LocalAccountId,
            CredentialId = entity.CredentialId,
            Kind = entity.Kind,
            Name = entity.Name,
            ExternalId = entity.ExternalId,
            CreatedWhen = entity.CreatedWhen,
            LastUsedWhen = entity.LastUsedWhen,
            FailureCount = entity.FailureCount,
            Data = entity.DataJson,
            HasSecret = entity.ProtectedSecret != null,
            ConcurrencyToken = entity.ConcurrencyToken,
        };

    /// <summary>
    /// Maps a credential entity to a transfer record, which carries the protected secret. The entity needs its
    /// <c>Tenant</c> and <c>Account</c> navigations loaded.
    /// </summary>
    /// <param name="entity">The credential entity.</param>
    /// <param name="localAccountId">The identifier of the account that holds the credential.</param>
    /// <returns>The transfer record.</returns>
    private static LocalAccountCredentialTransferRecord MapToCredentialTransferRecord(
        LocalAccountCredentialEntity entity,
        string localAccountId
    ) =>
        new()
        {
            LocalAccountId = localAccountId,
            CredentialId = entity.CredentialId,
            Kind = entity.Kind,
            Name = entity.Name,
            ExternalId = entity.ExternalId,
            CreatedWhen = entity.CreatedWhen,
            LastUsedWhen = entity.LastUsedWhen,
            FailureCount = entity.FailureCount,
            Data = entity.DataJson,
            ConcurrencyToken = entity.ConcurrencyToken,
            ProtectedSecret = entity.ProtectedSecret,
        };

    /// <summary>
    /// Gets the entity of a credential of an account, with its <c>Tenant</c> and <c>Account</c> loaded.
    /// </summary>
    /// <param name="account">The account entity that holds the credential.</param>
    /// <param name="credentialId">The identifier of the credential.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The credential entity, or <see langword="null"/> when the account has no such credential.</returns>
    private async ValueTask<LocalAccountCredentialEntity?> GetCredentialEntityOrDefaultAsync(
        LocalAccountEntity account,
        string credentialId,
        CancellationToken cancellationToken
    )
    {
        var normalizedCredentialId = Normalize(credentialId);
        var accountKey = account.Id;
        return await Credentials
            .Include(entity => entity.Tenant)
            .Include(entity => entity.Account)
            .FirstOrDefaultAsync(
                entity =>
                    entity.LocalAccountId == accountKey
                    && entity.NormalizedCredentialId == normalizedCredentialId,
                cancellationToken
            );
    }

    /// <inheritdoc />
    async ValueTask<
        IReadOnlyList<PersistedLocalAccountCredential>
    > ILocalAccountCredentialStore.GetByAccountAsync(
        string localAccountId,
        CancellationToken cancellationToken
    )
    {
        var account = await GetEntityByIdOrDefaultAsync(localAccountId, cancellationToken);
        if (account is null)
        {
            return [];
        }

        var accountKey = account.Id;
        return await Credentials
            .Where(entity => entity.LocalAccountId == accountKey)
            .OrderBy(entity => entity.CreatedWhen)
            .ThenBy(entity => entity.CredentialId)
            .Select(CredentialMetadata)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    async ValueTask<PersistedLocalAccountCredential?> ILocalAccountCredentialStore.GetByExternalIdOrDefaultAsync(
        string kind,
        string externalId,
        CancellationToken cancellationToken
    )
    {
        return await Credentials
            .Where(credential => credential.Kind == kind && credential.ExternalId == externalId)
            .Select(CredentialMetadata)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <inheritdoc />
    async ValueTask<bool> ILocalAccountCredentialStore.AddAsync(
        PersistedLocalAccountCredential credential,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken
    )
    {
        var account = await GetEntityByIdAsync(credential.LocalAccountId, cancellationToken);
        var tenantEntity = account.Tenant;

        if (credential.ExternalId is { } externalId)
        {
            var normalizedTenantId = tenantEntity.NormalizedTenantId;
            var kind = credential.Kind;
            var isTaken =
                Credentials.Local.Any(entity =>
                    entity.NormalizedTenantId == normalizedTenantId
                    && entity.Kind == kind
                    && entity.ExternalId == externalId
                )
                || await Credentials
                    // Cross-tenant: the credential's account names its tenant, which need not be the ambient tenant.
                    .IgnoreQueryFilters()
                    .AnyAsync(
                        entity =>
                            entity.NormalizedTenantId == normalizedTenantId
                            && entity.Kind == kind
                            && entity.ExternalId == externalId,
                        cancellationToken
                    );
            if (isTaken)
            {
                return false;
            }
        }

        var credentialId = string.IsNullOrEmpty(credential.CredentialId)
            ? NextId().ToString("N")
            : credential.CredentialId;

        string? protectedSecret = null;
        if (!secret.IsEmpty)
        {
            var owner = SecretOwner.ForTenant(tenantEntity.TenantId);
            var protector = await ProtectorProvider.GetProtectorAsync(owner, [], cancellationToken);
            var context = SecretProtectionContext.ForAccountCredential(
                account.LocalAccountId,
                credential.Kind,
                credentialId
            );
            protectedSecret = protector.ProtectToString(secret.Span, context);
        }

        var entity = new LocalAccountCredentialEntity
        {
            Id = NextId(),
            TenantId = tenantEntity.Id,
            NormalizedTenantId = tenantEntity.NormalizedTenantId,
            Tenant = tenantEntity,
            LocalAccountId = account.Id,
            Account = account,
            CredentialId = credentialId,
            NormalizedCredentialId = Normalize(credentialId),
            Kind = credential.Kind,
            Name = credential.Name,
            ExternalId = credential.ExternalId,
            CreatedWhen = credential.CreatedWhen,
            LastUsedWhen = credential.LastUsedWhen,
            FailureCount = credential.FailureCount,
            DataJson = credential.Data,
            ProtectedSecret = protectedSecret,
            ConcurrencyToken = NextConcurrencyToken(),
        };

        await Credentials.AddAsync(entity, cancellationToken);
        return true;
    }

    /// <inheritdoc />
    async ValueTask ILocalAccountCredentialStore.UpdateAsync(
        PersistedLocalAccountCredential credential,
        CancellationToken cancellationToken
    )
    {
        var account = await GetEntityByIdAsync(credential.LocalAccountId, cancellationToken);
        var entity =
            await GetCredentialEntityOrDefaultAsync(
                account,
                credential.CredentialId,
                cancellationToken
            )
            ?? throw new InvalidOperationException(
                $"A credential with '{credential.CredentialId}' was not found."
            );

        // The save fails when another save changed the row since the caller read it.
        DbContext.Entry(entity).Property(e => e.ConcurrencyToken).OriginalValue =
            credential.ConcurrencyToken;

        entity.Name = credential.Name;
        entity.LastUsedWhen = credential.LastUsedWhen;
        entity.FailureCount = credential.FailureCount;
        entity.DataJson = credential.Data;
    }

    /// <inheritdoc />
    async ValueTask ILocalAccountCredentialStore.RemoveAsync(
        PersistedLocalAccountCredential credential,
        CancellationToken cancellationToken
    )
    {
        var account = await GetEntityByIdOrDefaultAsync(
            credential.LocalAccountId,
            cancellationToken
        );
        var entity = account is null
            ? null
            : await GetCredentialEntityOrDefaultAsync(
                account,
                credential.CredentialId,
                cancellationToken
            );
        if (entity is null)
        {
            throw new StoreConcurrencyException("The credential was removed by another request.");
        }

        // The save fails when another save changed the row since the caller read it.
        DbContext.Entry(entity).Property(e => e.ConcurrencyToken).OriginalValue =
            credential.ConcurrencyToken;

        Credentials.Remove(entity);
    }

    /// <inheritdoc />
    async ValueTask<
        IReadOnlyList<PersistedLocalAccountCredential>
    > ILocalAccountCredentialStore.RemoveAllAsync(
        string localAccountId,
        CancellationToken cancellationToken
    )
    {
        var account = await GetEntityByIdOrDefaultAsync(localAccountId, cancellationToken);
        if (account is null)
        {
            return [];
        }

        var accountKey = account.Id;
        var entities = await Credentials
            .Include(entity => entity.Tenant)
            .Include(entity => entity.Account)
            .Where(entity => entity.LocalAccountId == accountKey)
            .OrderBy(entity => entity.CreatedWhen)
            .ThenBy(entity => entity.CredentialId)
            .ToListAsync(cancellationToken);

        var removed = entities.Select(MapFromCredentialEntity).ToList();
        Credentials.RemoveRange(entities);
        return removed;
    }

    /// <inheritdoc />
    async ValueTask<bool> ILocalAccountCredentialStore.RevealSecretAsync(
        string localAccountId,
        string credentialId,
        IBufferWriter<byte> destination,
        CancellationToken cancellationToken
    )
    {
        var account = await GetEntityByIdOrDefaultAsync(localAccountId, cancellationToken);
        if (account is null)
        {
            return false;
        }

        var entity = await GetCredentialEntityOrDefaultAsync(
            account,
            credentialId,
            cancellationToken
        );
        if (entity?.ProtectedSecret is not { Length: > 0 } envelope)
        {
            return false;
        }

        var owner = SecretOwner.ForTenant(entity.Tenant.TenantId);
        var protector = await ProtectorProvider.GetProtectorAsync(
            owner,
            [envelope],
            cancellationToken
        );
        var context = SecretProtectionContext.ForAccountCredential(
            entity.Account.LocalAccountId,
            entity.Kind,
            entity.CredentialId
        );
        var writer = destination;
        protector.Unprotect(envelope, context, ref writer);
        return true;
    }

    private async ValueTask<TenantEntity> GetTenantEntityAsync(
        string tenantId,
        CancellationToken cancellationToken
    )
    {
        var normalizedTenantId = Normalize(tenantId);
        var tenantEntity = await DbContext
            .Set<TenantEntity>()
            .SingleOrDefaultAsync(
                tenant => tenant.NormalizedTenantId == normalizedTenantId,
                cancellationToken
            );
        return tenantEntity
            ?? throw new InvalidOperationException(
                $"An OpenId Tenant with '{tenantId}' was not found."
            );
    }

    /// <summary>
    /// Gets the connection entity with the specified identifier within the ambient tenant, or in every tenant when the
    /// context is unscoped.
    /// </summary>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The connection entity, or <see langword="null"/> when none matches.</returns>
    /// <remarks>
    /// The change tracker answers first, so a connection added in the same unit of work resolves.
    /// </remarks>
    private async ValueTask<ConnectionEntity?> GetConnectionOrDefaultAsync(
        string connectionId,
        CancellationToken cancellationToken
    )
    {
        var normalizedConnectionId = Normalize(connectionId);
        var isUnscoped = DbContext.IsUnscoped;
        var ambientTenantId = DbContext.NormalizedAmbientTenantId;
        // The change tracker answers first, so a connection added in the same unit of work resolves.
        var tracked = DbContext
            .Set<ConnectionEntity>()
            .Local.FirstOrDefault(connection =>
                connection.NormalizedConnectionId == normalizedConnectionId
                && (isUnscoped || connection.NormalizedTenantId == ambientTenantId)
            );
        return tracked
            ?? await DbContext
                .Set<ConnectionEntity>()
                .SingleOrDefaultAsync(
                    connection => connection.NormalizedConnectionId == normalizedConnectionId,
                    cancellationToken
                );
    }

    /// <summary>
    /// Gets the connection entity with the specified identifier within the specified tenant.
    /// </summary>
    /// <param name="tenantEntity">The tenant that owns the connection.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The connection entity.</returns>
    /// <exception cref="InvalidOperationException">The tenant has no such connection.</exception>
    /// <remarks>
    /// The change tracker answers first, so a connection added in the same unit of work resolves.
    /// </remarks>
    private async ValueTask<ConnectionEntity> GetTenantConnectionAsync(
        TenantEntity tenantEntity,
        string connectionId,
        CancellationToken cancellationToken
    )
    {
        var normalizedConnectionId = Normalize(connectionId);
        var tenantKey = tenantEntity.Id;
        // The change tracker answers first, so a connection added in the same unit of work resolves.
        var tracked = DbContext
            .Set<ConnectionEntity>()
            .Local.FirstOrDefault(connection =>
                connection.TenantId == tenantKey
                && connection.NormalizedConnectionId == normalizedConnectionId
            );
        var connectionEntity =
            tracked
            ?? await DbContext
                .Set<ConnectionEntity>()
                // Cross-tenant: the account names its tenant, which need not be the ambient tenant when written.
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(
                    connection =>
                        connection.TenantId == tenantKey
                        && connection.NormalizedConnectionId == normalizedConnectionId,
                    cancellationToken
                );
        return connectionEntity
            ?? throw new InvalidOperationException(
                $"A connection with '{connectionId}' was not found."
            );
    }

    /// <summary>
    /// Gets the account of a connection with the specified user name.
    /// </summary>
    /// <param name="connectionEntity">The connection that holds the account.</param>
    /// <param name="userName">The user name, before normalization.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account entity, or <see langword="null"/> when none matches.</returns>
    private ValueTask<LocalAccountEntity?> GetEntityByUserNameOrDefaultAsync(
        ConnectionEntity connectionEntity,
        string userName,
        CancellationToken cancellationToken
    )
    {
        var connectionKey = connectionEntity.Id;
        var normalizedUserName = Normalize(userName);
        return GetEntityOrDefaultAsync(
            entity =>
                entity.ConnectionId == connectionKey
                && entity.NormalizedUserName == normalizedUserName,
            cancellationToken
        );
    }

    /// <summary>
    /// Gets the account of a connection with the specified email address.
    /// </summary>
    /// <param name="connectionEntity">The connection that holds the account.</param>
    /// <param name="email">The email address, before normalization.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account entity, or <see langword="null"/> when none matches.</returns>
    private ValueTask<LocalAccountEntity?> GetEntityByEmailOrDefaultAsync(
        ConnectionEntity connectionEntity,
        string email,
        CancellationToken cancellationToken
    )
    {
        var connectionKey = connectionEntity.Id;
        var normalizedEmail = Normalize(email);
        return GetEntityOrDefaultAsync(
            entity =>
                entity.ConnectionId == connectionKey && entity.NormalizedEmail == normalizedEmail,
            cancellationToken
        );
    }

    /// <summary>
    /// Gets the account of a connection that the sign-in identifier names by user name or email address.
    /// </summary>
    /// <param name="connectionEntity">The connection that holds the account.</param>
    /// <param name="identifier">The identifier, which carries a user name, an email address or both.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account entity, or <see langword="null"/> when none matches.</returns>
    /// <remarks>
    /// Each value the identifier carries is looked up whatever the other finds, so the work does not tell which one
    /// matched; the user name's match wins.
    /// </remarks>
    private async ValueTask<LocalAccountEntity?> GetEntityByIdentifierOrDefaultAsync(
        ConnectionEntity connectionEntity,
        LocalAccountSignInIdentifier identifier,
        CancellationToken cancellationToken
    )
    {
        LocalAccountEntity? byUserName = null;
        if (identifier.UserName is { } userName)
        {
            byUserName = await GetEntityByUserNameOrDefaultAsync(
                connectionEntity,
                userName,
                cancellationToken
            );
        }

        LocalAccountEntity? byEmail = null;
        if (identifier.Email is { } email)
        {
            byEmail = await GetEntityByEmailOrDefaultAsync(
                connectionEntity,
                email,
                cancellationToken
            );
        }

        return byUserName ?? byEmail;
    }

    private ValueTask<LocalAccountEntity?> GetEntityByIdOrDefaultAsync(
        string localAccountId,
        CancellationToken cancellationToken
    )
    {
        var normalizedLocalAccountId = Normalize(localAccountId);
        return GetEntityOrDefaultAsync(
            entity => entity.NormalizedLocalAccountId == normalizedLocalAccountId,
            cancellationToken
        );
    }

    private async ValueTask<LocalAccountEntity> GetEntityByIdAsync(
        string localAccountId,
        CancellationToken cancellationToken
    )
    {
        var entity = await GetEntityByIdOrDefaultAsync(localAccountId, cancellationToken);
        return entity
            ?? throw new InvalidOperationException(
                $"A local account with '{localAccountId}' was not found."
            );
    }
}
