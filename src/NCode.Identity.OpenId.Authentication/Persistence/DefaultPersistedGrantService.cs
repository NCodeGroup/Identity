// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;
using NCode.Jose.Time;

namespace NCode.Identity.OpenId.Authentication.Persistence;

/// <summary>
/// Provides a default implementation for the <see cref="IPersistedGrantService"/> abstraction.
/// </summary>
internal class DefaultPersistedGrantService(
    TimeProvider timeProvider,
    ICryptoService cryptoService,
    IStoreManagerFactory storeManagerFactory,
    IGrantPayloadProtector payloadProtector,
    IJobDispatcher jobDispatcher
) : IPersistedGrantService
{
    // The attempts that a write which must not lose a race makes, each in a new unit of work. See ADR-1222.
    private const int MaxSaveAttempts = 3;

    /// <summary>
    /// The bytes between the tenant identifier and the grant's key in the hashed input.
    /// </summary>
    private static ReadOnlySpan<byte> TenantDelimiter => "~~"u8;

    private TimeProvider TimeProvider { get; } = timeProvider;
    private ICryptoService CryptoService { get; } = cryptoService;
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;
    private IGrantPayloadProtector PayloadProtector { get; } = payloadProtector;
    private IJobDispatcher JobDispatcher { get; } = jobDispatcher;

    /// <summary>
    /// Dispatches the jobs that follow a change in the unit of work that writes it, before its save, so they commit
    /// with the change or not at all.
    /// </summary>
    /// <param name="unitOfWork">The unit of work that writes the change.</param>
    /// <param name="jobs">The jobs that follow the change, empty for none.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    // See ADR-1558.
    private async ValueTask EnlistAsync(
        IStoreManager unitOfWork,
        IReadOnlyList<IDispatchJob> jobs,
        CancellationToken cancellationToken
    )
    {
        foreach (var job in jobs)
            await JobDispatcher.DispatchAsync(unitOfWork, job, options: null, cancellationToken);
    }

    /// <summary>
    /// Hashes the UTF-8 bytes of the tenant identifier, the delimiter and the grant's key with SHA-256, the key's bytes
    /// in a sensitive rental that is zeroed once hashed, and returns the hash as Base64.
    /// </summary>
    /// <param name="tenantId">The tenant identifier that scopes the grant.</param>
    /// <param name="grantKey">The characters of the grant's key.</param>
    /// <returns>The Base64 SHA-256 hash that keys the grant in storage.</returns>
    // See ADR-1050.
    private static string HashKey(string tenantId, ReadOnlySpan<char> grantKey)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        using var tenantLease = SecureEncoding.UTF8.RentBytes(
            tenantId,
            isSensitive: false,
            out Span<byte> tenantBytes
        );
        hash.AppendData(tenantBytes);

        hash.AppendData(TenantDelimiter);

        using var keyLease = SecureEncoding.UTF8.RentBytes(
            grantKey,
            isSensitive: true,
            out Span<byte> keyBytes
        );
        hash.AppendData(keyBytes);

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        hash.GetHashAndReset(digest);
        return BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.Base64);
    }

    /// <summary>
    /// Builds the identifier of a grant from the key's characters, which are hashed and never kept.
    /// </summary>
    /// <param name="tenantId">The tenant identifier that scopes the grant.</param>
    /// <param name="grantType">The type of the grant.</param>
    /// <param name="grantKey">The characters of the grant's key.</param>
    /// <returns>The identifier of the grant, which carries the hash of the key and not the key.</returns>
    private static PersistedGrantId CreateGrantId(
        string tenantId,
        string grantType,
        ReadOnlySpan<char> grantKey
    )
    {
        var hashedKey = HashKey(tenantId, grantKey);
        return new PersistedGrantId
        {
            TenantId = tenantId,
            GrantType = grantType,
            HashedKey = hashedKey,
        };
    }

    /// <inheritdoc />
    public PersistedGrantId CreateGrantId(string tenantId, string grantType, string grantKey)
    {
        ArgumentNullException.ThrowIfNull(grantKey);
        var characters = grantKey.AsSpan();
        return CreateGrantId(tenantId, grantType, characters);
    }

    /// <inheritdoc />
    public PersistedGrantId CreateGrantId(string tenantId, string grantType, Secret<char> grantKey)
    {
        ArgumentNullException.ThrowIfNull(grantKey);
        var characters = grantKey.Reveal();
        return CreateGrantId(tenantId, grantType, characters);
    }

    /// <inheritdoc />
    public async ValueTask<string> AddAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        PersistedGrant<TPayload> grant,
        DateTimeOffset createdWhen,
        TimeSpan? lifetime,
        CancellationToken cancellationToken
    )
    {
        if (grant.Status != PersistedGrantStatus.Active)
            throw new InvalidOperationException("The grant must be active.");

        var envelope = await CreateEnvelopeAsync(
            openIdContext,
            grantId,
            grant,
            createdWhen,
            lifetime,
            cancellationToken
        );

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IGrantStore>();

        await store.AddAsync(envelope, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);

        return envelope.GrantId;
    }

    private async ValueTask<PersistedGrant> CreateEnvelopeAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        PersistedGrant<TPayload> grant,
        DateTimeOffset createdWhen,
        TimeSpan? lifetime,
        CancellationToken cancellationToken
    )
    {
        var openIdEnvironment = openIdContext.Environment;

        var hashedKey = grantId.HashedKey;

        var expiresWhen = createdWhen + lifetime;

        var protectedPayload = await PayloadProtector.ProtectAsync(
            grant.TenantId,
            hashedKey,
            grant.Payload,
            openIdEnvironment.JsonSerializerOptions,
            cancellationToken
        );

        return new PersistedGrant
        {
            GrantType = grantId.GrantType,
            HashedKey = hashedKey,
            GrantId = CryptoService.GenerateResourceId(),
            TenantId = grant.TenantId,
            ClientId = grant.ClientId,
            SubjectId = grant.SubjectId,
            SessionId = grant.SessionId,
            RefreshTokenLineageId = grant.RefreshTokenLineageId,
            CreatedWhen = createdWhen,
            ExpiresWhen = expiresWhen,
            RevokedWhen = null,
            ConsumedWhen = null,
            ProtectedPayload = protectedPayload,
        };
    }

    private static PersistedGrantStatus GetStatus(DateTimeOffset utcNow, PersistedGrant envelope)
    {
        if (envelope.RevokedWhen is not null)
            return PersistedGrantStatus.Revoked;

        // ReSharper disable once ConvertIfStatementToReturnStatement
        if (envelope.ExpiresWhen <= utcNow)
            return PersistedGrantStatus.Expired;

        return PersistedGrantStatus.Active;
    }

    /// <inheritdoc />
    public async ValueTask<PersistedGrant<TPayload>?> GetOrDefaultAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        CancellationToken cancellationToken
    )
    {
        var utcNow = TimeProvider.GetUtcNowWithPrecisionInSeconds();
        var openIdEnvironment = openIdContext.Environment;

        var grantType = grantId.GrantType;
        var hashedKey = grantId.HashedKey;

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IGrantStore>();

        var envelope = await store.GetOrDefaultAsync(grantType, hashedKey, cancellationToken);
        if (envelope == null)
            return null;

        if (!string.Equals(envelope.TenantId, grantId.TenantId, StringComparison.Ordinal))
            return null;

        var payload = await PayloadProtector.UnprotectOrDefaultAsync<TPayload>(
            envelope.TenantId,
            envelope.GrantType,
            envelope.HashedKey,
            envelope.ProtectedPayload,
            openIdEnvironment.JsonSerializerOptions,
            cancellationToken
        );
        if (payload is null)
            return null;

        var status = GetStatus(utcNow, envelope);
        var persistedGrant = new PersistedGrant<TPayload>
        {
            Status = status,
            TenantId = envelope.TenantId,
            ClientId = envelope.ClientId,
            SubjectId = envelope.SubjectId,
            SessionId = envelope.SessionId,
            RefreshTokenLineageId = envelope.RefreshTokenLineageId,
            ExpiresWhen = envelope.ExpiresWhen,
            ConsumedWhen = envelope.ConsumedWhen,
            Payload = payload.Value,
        };

        return persistedGrant;
    }

    /// <inheritdoc />
    public async ValueTask<PersistedGrant<TPayload>?> ConsumeOnceOrDefault<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        CancellationToken cancellationToken
    )
    {
        var utcNow = TimeProvider.GetUtcNowWithPrecisionInSeconds();
        var openIdEnvironment = openIdContext.Environment;

        var grantType = grantId.GrantType;
        var hashedKey = grantId.HashedKey;

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IGrantStore>();

        var envelope = await store.GetOrDefaultAsync(grantType, hashedKey, cancellationToken);
        if (envelope == null)
            return null;

        if (!string.Equals(envelope.TenantId, grantId.TenantId, StringComparison.Ordinal))
            return null;

        var status = GetStatus(utcNow, envelope);
        var isConsumed = envelope.ConsumedWhen is not null;
        if (status != PersistedGrantStatus.Active || isConsumed)
            return null;

        var payload = await PayloadProtector.UnprotectOrDefaultAsync<TPayload>(
            envelope.TenantId,
            envelope.GrantType,
            envelope.HashedKey,
            envelope.ProtectedPayload,
            openIdEnvironment.JsonSerializerOptions,
            cancellationToken
        );
        if (payload is null)
            return null;

        envelope.ConsumedWhen = utcNow;

        try
        {
            await store.UpdateAsync(envelope, cancellationToken);

            await storeManager.SaveChangesAsync(cancellationToken);
        }
        catch (StoreConcurrencyException)
        {
            // Another request spent the grant after it was read, so this one is answered as a second spend.
            // See ADR-1012.
            return null;
        }

        var persistedGrant = new PersistedGrant<TPayload>
        {
            Status = status,
            TenantId = envelope.TenantId,
            ClientId = envelope.ClientId,
            SubjectId = envelope.SubjectId,
            SessionId = envelope.SessionId,
            RefreshTokenLineageId = envelope.RefreshTokenLineageId,
            ExpiresWhen = envelope.ExpiresWhen,
            ConsumedWhen = utcNow,
            Payload = payload.Value,
        };

        return persistedGrant;
    }

    /// <inheritdoc />
    public async ValueTask<bool> SetRevokedOnceAsync(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        DateTimeOffset revokedWhen,
        CancellationToken cancellationToken
    )
    {
        var grantType = grantId.GrantType;
        var hashedKey = grantId.HashedKey;

        for (var attempt = 1; ; attempt++)
        {
            await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
            var store = storeManager.GetStore<IGrantStore>();

            var envelope = await store.GetOrDefaultAsync(grantType, hashedKey, cancellationToken);
            if (envelope is null)
                return false;

            if (!string.Equals(envelope.TenantId, grantId.TenantId, StringComparison.Ordinal))
                return false;

            if (envelope.RevokedWhen is not null)
                return false;

            envelope.RevokedWhen = revokedWhen;

            try
            {
                await store.UpdateAsync(envelope, cancellationToken);

                await storeManager.SaveChangesAsync(cancellationToken);

                return true;
            }
            catch (StoreConcurrencyException) when (attempt < MaxSaveAttempts)
            {
                // A concurrent write changed the grant after it was read, such as a sliding-expiration update. A
                // revocation must win, so it reads the grant again. See ADR-1222.
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<PersistedGrant<TPayload>?> RevokeSessionOnceAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        DateTimeOffset revokedWhen,
        CancellationToken cancellationToken
    ) =>
        RevokeSessionOnceAsync<TPayload>(
            openIdContext,
            grantId,
            revokedWhen,
            static (_, _) => ValueTask.FromResult<IReadOnlyList<IDispatchJob>>([]),
            cancellationToken
        );

    /// <inheritdoc />
    public async ValueTask<PersistedGrant<TPayload>?> RevokeSessionOnceAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        DateTimeOffset revokedWhen,
        Func<
            PersistedGrant<TPayload>,
            CancellationToken,
            ValueTask<IReadOnlyList<IDispatchJob>>
        > createJobsAsync,
        CancellationToken cancellationToken
    )
    {
        var grantType = grantId.GrantType;
        var hashedKey = grantId.HashedKey;

        for (var attempt = 1; ; attempt++)
        {
            await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
            var store = storeManager.GetStore<IGrantStore>();

            var envelope = await store.GetOrDefaultAsync(grantType, hashedKey, cancellationToken);
            if (envelope is null)
                return null;

            if (!string.Equals(envelope.TenantId, grantId.TenantId, StringComparison.Ordinal))
                return null;

            if (envelope.RevokedWhen is not null)
                return null;

            envelope.RevokedWhen = revokedWhen;

            // The session is returned as this call revokes it, so its termination notifies every client it lists. The
            // payload is read before the save so the jobs commit with the revocation, and a payload that cannot be read
            // never keeps a session active and dispatches no job. See ADR-1112 and ADR-1558.
            var payload = await PayloadProtector.UnprotectOrDefaultAsync<TPayload>(
                envelope.TenantId,
                envelope.GrantType,
                envelope.HashedKey,
                envelope.ProtectedPayload,
                openIdContext.Environment.JsonSerializerOptions,
                cancellationToken
            );

            PersistedGrant<TPayload>? revoked = null;
            if (payload is not null)
            {
                revoked = new PersistedGrant<TPayload>
                {
                    Status = PersistedGrantStatus.Revoked,
                    TenantId = envelope.TenantId,
                    ClientId = envelope.ClientId,
                    SubjectId = envelope.SubjectId,
                    SessionId = envelope.SessionId,
                    RefreshTokenLineageId = envelope.RefreshTokenLineageId,
                    ExpiresWhen = envelope.ExpiresWhen,
                    ConsumedWhen = envelope.ConsumedWhen,
                    Payload = payload.Value,
                };
            }

            // The jobs are created before the revocation is staged, so a signing or key service call never sits between
            // the staged writes and their save.
            IReadOnlyList<IDispatchJob> jobs = [];
            if (revoked is { } claimed)
                jobs = await createJobsAsync(claimed, cancellationToken);

            try
            {
                await store.UpdateAsync(envelope, cancellationToken);

                if (envelope.SessionId is { Length: > 0 } sessionId)
                {
                    // The grants issued under the session are revoked in the unit of work that revokes the session, so
                    // a failure after the claim leaves none of them active. See ADR-1223.
                    var grantFilter = new GrantFilter { SessionId = sessionId };
                    await store.RevokeWhereAsync(grantFilter, revokedWhen, cancellationToken);
                }

                await EnlistAsync(storeManager, jobs, cancellationToken);

                await storeManager.SaveChangesAsync(cancellationToken);
            }
            catch (StoreConcurrencyException) when (attempt < MaxSaveAttempts)
            {
                // A concurrent write changed the session or a grant issued under it after it was read. The revocation
                // reads them again, and a concurrent revocation of the session ends it with null.
                // See ADR-1222.
                continue;
            }

            return revoked;
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryRevokeOnceAsync(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        DateTimeOffset revokedWhen,
        CancellationToken cancellationToken
    )
    {
        var utcNow = TimeProvider.GetUtcNowWithPrecisionInSeconds();

        var grantType = grantId.GrantType;
        var hashedKey = grantId.HashedKey;

        for (var attempt = 1; ; attempt++)
        {
            await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
            var store = storeManager.GetStore<IGrantStore>();

            var envelope = await store.GetOrDefaultAsync(grantType, hashedKey, cancellationToken);
            if (envelope is null)
                return false;

            if (!string.Equals(envelope.TenantId, grantId.TenantId, StringComparison.Ordinal))
                return false;

            if (GetStatus(utcNow, envelope) != PersistedGrantStatus.Active)
                return false;

            envelope.RevokedWhen = revokedWhen;

            try
            {
                await store.UpdateAsync(envelope, cancellationToken);

                await storeManager.SaveChangesAsync(cancellationToken);

                return true;
            }
            catch (StoreConcurrencyException) when (attempt < MaxSaveAttempts)
            {
                // Another request changed the grant after it was read. A spend or a revocation leaves it inactive, and
                // the next read refuses it; a write that left it active, such as a retry within the reuse interval that
                // marks its lineage, is read again. See ADR-1216 and ADR-1217.
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<string?> ReplaceOnceOrDefault<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId replacedGrantId,
        PersistedGrantId grantId,
        PersistedGrant<TPayload> grant,
        DateTimeOffset createdWhen,
        TimeSpan? lifetime,
        CancellationToken cancellationToken
    )
    {
        if (grant.Status != PersistedGrantStatus.Active)
            throw new InvalidOperationException("The grant must be active.");

        var utcNow = TimeProvider.GetUtcNowWithPrecisionInSeconds();

        var replacedGrantType = replacedGrantId.GrantType;
        var replacedHashedKey = replacedGrantId.HashedKey;

        for (var attempt = 1; ; attempt++)
        {
            await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
            var store = storeManager.GetStore<IGrantStore>();

            var replaced = await store.GetOrDefaultAsync(
                replacedGrantType,
                replacedHashedKey,
                cancellationToken
            );
            if (replaced is null)
                return null;

            if (
                !string.Equals(
                    replaced.TenantId,
                    replacedGrantId.TenantId,
                    StringComparison.Ordinal
                )
            )
                return null;

            if (GetStatus(utcNow, replaced) != PersistedGrantStatus.Active)
                return null;

            // A rotation marks the grant it spends consumed, which tells a rotated refresh token from one revoked
            // otherwise. See ADR-1217.
            replaced.RevokedWhen = createdWhen;
            replaced.ConsumedWhen = createdWhen;

            var envelope = await CreateEnvelopeAsync(
                openIdContext,
                grantId,
                grant,
                createdWhen,
                lifetime,
                cancellationToken
            );

            try
            {
                await store.UpdateAsync(replaced, cancellationToken);
                await store.AddAsync(envelope, cancellationToken);

                await storeManager.SaveChangesAsync(cancellationToken);

                return envelope.GrantId;
            }
            catch (StoreConcurrencyException) when (attempt < MaxSaveAttempts)
            {
                // Another request changed the grant after it was read. A spend or a revocation leaves it inactive, and
                // the next read refuses it; a write that left it active, such as a retry within the reuse interval that
                // marks its lineage, is read again. See ADR-1216 and ADR-1217.
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<string?> AddToRefreshTokenLineageOrDefault<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        PersistedGrant<TPayload> grant,
        DateTimeOffset createdWhen,
        TimeSpan? lifetime,
        CancellationToken cancellationToken
    )
    {
        if (grant.Status != PersistedGrantStatus.Active)
            throw new InvalidOperationException("The grant must be active.");

        var refreshTokenLineageId = grant.RefreshTokenLineageId;
        if (string.IsNullOrEmpty(refreshTokenLineageId))
            throw new ArgumentException(
                "The grant must name a refresh-token rotation family.",
                nameof(grant)
            );

        var utcNow = TimeProvider.GetUtcNowWithPrecisionInSeconds();

        for (var attempt = 1; ; attempt++)
        {
            await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
            var store = storeManager.GetStore<IGrantStore>();

            var lineage = await store.GetActiveByRefreshTokenLineageAsync(
                refreshTokenLineageId,
                cancellationToken
            );

            var active = new List<PersistedGrant>(lineage.Count);
            foreach (var member in lineage)
            {
                if (!string.Equals(member.TenantId, grant.TenantId, StringComparison.Ordinal))
                    continue;

                if (GetStatus(utcNow, member) != PersistedGrantStatus.Active)
                    continue;

                active.Add(member);
            }

            if (active.Count == 0)
                return null;

            var envelope = await CreateEnvelopeAsync(
                openIdContext,
                grantId,
                grant,
                createdWhen,
                lifetime,
                cancellationToken
            );

            try
            {
                // Updating each active grant unchanged gives it a new concurrency token, so a concurrent revocation of
                // the family conflicts with this store whichever commits first.
                foreach (var member in active)
                {
                    await store.UpdateAsync(member, cancellationToken);
                }

                await store.AddAsync(envelope, cancellationToken);

                await storeManager.SaveChangesAsync(cancellationToken);

                return envelope.GrantId;
            }
            catch (StoreConcurrencyException) when (attempt < MaxSaveAttempts)
            {
                // Another request changed a grant of the family after it was read. The next read sees which grants are
                // still active, and a family with none stores nothing. See ADR-1217.
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<long> RevokeByRefreshTokenLineageAsync(
        OpenIdContext openIdContext,
        string refreshTokenLineageId,
        DateTimeOffset revokedWhen,
        CancellationToken cancellationToken
    )
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await RevokeLineageOnceAsync(
                    refreshTokenLineageId,
                    revokedWhen,
                    cancellationToken
                );
            }
            catch (StoreConcurrencyException) when (attempt < MaxSaveAttempts)
            {
                // A grant of the lineage changed after it was read, such as a rotation that committed in between. A
                // revocation must win, so it reads the lineage again. See ADR-1217.
            }
        }
    }

    private async ValueTask<long> RevokeLineageOnceAsync(
        string refreshTokenLineageId,
        DateTimeOffset revokedWhen,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IGrantStore>();

        var count = await store.RevokeByRefreshTokenLineageAsync(
            refreshTokenLineageId,
            revokedWhen,
            cancellationToken
        );

        await storeManager.SaveChangesAsync(cancellationToken);

        return count;
    }

    /// <inheritdoc />
    public ValueTask<long> RevokeWhereAsync(
        OpenIdContext openIdContext,
        GrantFilter filter,
        DateTimeOffset revokedWhen,
        CancellationToken cancellationToken
    ) => RevokeWhereAsync(openIdContext, filter, revokedWhen, jobs: [], cancellationToken);

    /// <inheritdoc />
    public async ValueTask<long> RevokeWhereAsync(
        OpenIdContext openIdContext,
        GrantFilter filter,
        DateTimeOffset revokedWhen,
        IReadOnlyList<IDispatchJob> jobs,
        CancellationToken cancellationToken
    )
    {
        if (filter.IsEmpty)
            throw new ArgumentException(
                "The filter must select grants by at least one criterion.",
                nameof(filter)
            );

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await RevokeWhereOnceAsync(filter, revokedWhen, jobs, cancellationToken);
            }
            catch (StoreConcurrencyException) when (attempt < MaxSaveAttempts)
            {
                // A selected grant changed after it was read, such as a sliding-expiration update or a rotation that
                // committed in between. A revocation must win, so it reads the grants again. See ADR-1222.
            }
        }
    }

    private async ValueTask<long> RevokeWhereOnceAsync(
        GrantFilter filter,
        DateTimeOffset revokedWhen,
        IReadOnlyList<IDispatchJob> jobs,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IGrantStore>();

        var count = await store.RevokeWhereAsync(filter, revokedWhen, cancellationToken);
        await EnlistAsync(storeManager, jobs, cancellationToken);

        await storeManager.SaveChangesAsync(cancellationToken);

        return count;
    }

    /// <inheritdoc />
    public async ValueTask UpdateExpirationAsync(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken
    )
    {
        var grantType = grantId.GrantType;
        var hashedKey = grantId.HashedKey;

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IGrantStore>();

        var envelope = await store.GetOrDefaultAsync(grantType, hashedKey, cancellationToken);
        if (envelope == null)
            return;

        if (!string.Equals(envelope.TenantId, grantId.TenantId, StringComparison.Ordinal))
            return;

        envelope.ExpiresWhen = expiresWhen;

        try
        {
            await store.UpdateAsync(envelope, cancellationToken);

            await storeManager.SaveChangesAsync(cancellationToken);
        }
        catch (StoreConcurrencyException)
        {
            // Another request changed the grant after it was read, such as a concurrent refresh that extended it, and
            // its change stands. See ADR-1216.
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> UpdatePayloadAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        Func<PersistedGrant<TPayload>, PersistedGrantUpdate<TPayload>?> update,
        CancellationToken cancellationToken
    ) =>
        UpdatePayloadAsync<TPayload>(
            openIdContext,
            grantId,
            (stored, _) =>
            {
                var change = update(stored);
                return ValueTask.FromResult(change);
            },
            cancellationToken
        );

    /// <inheritdoc />
    public ValueTask<bool> UpdatePayloadIncludingExpiredAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        Func<PersistedGrant<TPayload>, PersistedGrantUpdate<TPayload>?> update,
        CancellationToken cancellationToken
    ) =>
        UpdatePayloadCoreAsync<TPayload>(
            openIdContext,
            grantId,
            includeExpired: true,
            (stored, _) =>
            {
                var change = update(stored);
                return ValueTask.FromResult(change);
            },
            cancellationToken
        );

    /// <inheritdoc />
    public ValueTask<bool> UpdatePayloadAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        Func<
            PersistedGrant<TPayload>,
            CancellationToken,
            ValueTask<PersistedGrantUpdate<TPayload>?>
        > update,
        CancellationToken cancellationToken
    ) =>
        UpdatePayloadCoreAsync(
            openIdContext,
            grantId,
            includeExpired: false,
            update,
            cancellationToken
        );

    /// <summary>
    /// Changes the payload of a grant with a function that may run again after a concurrent change, dispatching the
    /// change's jobs in the unit of work that writes it.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> associated with the current request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant.</param>
    /// <param name="includeExpired">Whether a grant whose lifetime has passed is changed too.</param>
    /// <param name="update">The function that receives the grant as stored and returns the change to apply, or
    /// <c>null</c> to leave it unchanged.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <typeparam name="TPayload">The type of the payload for the persisted grant.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing <c>true</c> when
    /// this call changed the grant, and <c>false</c> when the grant is missing or not changeable or the function
    /// returned <c>null</c>.</returns>
    private async ValueTask<bool> UpdatePayloadCoreAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        bool includeExpired,
        Func<
            PersistedGrant<TPayload>,
            CancellationToken,
            ValueTask<PersistedGrantUpdate<TPayload>?>
        > update,
        CancellationToken cancellationToken
    )
    {
        var grantType = grantId.GrantType;
        var hashedKey = grantId.HashedKey;

        for (var attempt = 1; ; attempt++)
        {
            var utcNow = TimeProvider.GetUtcNowWithPrecisionInSeconds();

            await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
            var store = storeManager.GetStore<IGrantStore>();

            var envelope = await store.GetOrDefaultAsync(grantType, hashedKey, cancellationToken);
            if (envelope is null)
                return false;

            if (!string.Equals(envelope.TenantId, grantId.TenantId, StringComparison.Ordinal))
                return false;

            var status = GetStatus(utcNow, envelope);
            if (
                status != PersistedGrantStatus.Active
                && !(includeExpired && status == PersistedGrantStatus.Expired)
            )
            {
                return false;
            }

            var jsonSerializerOptions = openIdContext.Environment.JsonSerializerOptions;

            var storedPayload = await PayloadProtector.UnprotectOrDefaultAsync<TPayload>(
                envelope.TenantId,
                envelope.GrantType,
                envelope.HashedKey,
                envelope.ProtectedPayload,
                jsonSerializerOptions,
                cancellationToken
            );
            if (storedPayload is null)
                return false;

            var stored = new PersistedGrant<TPayload>
            {
                Status = status,
                TenantId = envelope.TenantId,
                ClientId = envelope.ClientId,
                SubjectId = envelope.SubjectId,
                SessionId = envelope.SessionId,
                RefreshTokenLineageId = envelope.RefreshTokenLineageId,
                ExpiresWhen = envelope.ExpiresWhen,
                ConsumedWhen = envelope.ConsumedWhen,
                Payload = storedPayload.Value,
            };

            if (await update(stored, cancellationToken) is not { } change)
                return false;

            envelope.ProtectedPayload = await PayloadProtector.ProtectAsync(
                envelope.TenantId,
                envelope.HashedKey,
                change.Payload,
                jsonSerializerOptions,
                cancellationToken
            );

            if (change.ExpiresWhen is { } expiresWhen)
                envelope.ExpiresWhen = expiresWhen;

            try
            {
                await store.UpdateAsync(envelope, cancellationToken);
                await EnlistAsync(storeManager, change.Jobs, cancellationToken);

                await storeManager.SaveChangesAsync(cancellationToken);

                return true;
            }
            catch (StoreConcurrencyException) when (attempt < MaxSaveAttempts)
            {
                // Another request changed the grant after it was read, so the update is applied to the grant as it is
                // stored now. See ADR-1222.
            }
        }
    }
}
