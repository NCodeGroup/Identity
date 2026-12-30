// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Buffers;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.Stores;

namespace NCode.Identity.OpenId.Authentication.Persistence;

/// <summary>
/// Provides an abstraction for persisting any type of grant and their payloads to storage.
/// </summary>
[PublicAPI]
public interface IPersistedGrantService
{
    /// <summary>
    /// Creates the identifier of a persisted grant whose key a caller presented as text, such as a code in a request.
    /// </summary>
    /// <param name="tenantId">The tenant identifier that scopes the grant.</param>
    /// <param name="grantType">The type of the grant.</param>
    /// <param name="grantKey">The grant's key, which only its hash outlives.</param>
    /// <returns>The <see cref="PersistedGrantId"/> that carries the hash of the tenant and the key.</returns>
    PersistedGrantId CreateGrantId(string tenantId, string grantType, string grantKey);

    /// <summary>
    /// Creates the identifier of a persisted grant whose key the server generated as a secret, such as a registration
    /// access token, without copying the key's characters into a <see cref="string"/>.
    /// </summary>
    /// <param name="tenantId">The tenant identifier that scopes the grant.</param>
    /// <param name="grantType">The type of the grant.</param>
    /// <param name="grantKey">The secret that holds the grant's key, which the caller keeps and disposes.</param>
    /// <returns>The <see cref="PersistedGrantId"/> that carries the hash of the tenant and the key.</returns>
    PersistedGrantId CreateGrantId(string tenantId, string grantType, Secret<char> grantKey);

    /// <summary>
    /// Persists a grant with the specified details to storage.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant.</param>
    /// <param name="grant">Contains the payload of the persisted grant.</param>
    /// <param name="createdWhen">The <see cref="DateTimeOffset"/> when the grant was created.</param>
    /// <param name="lifetime">The optional lifetime of the persisted grant. If <c>null</c>, the grant does not
    /// expire.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <typeparam name="TPayload">The type of the payload for the persisted grant.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the opaque,
    /// server-generated public identifier of the persisted grant.</returns>
    ValueTask<string> AddAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        PersistedGrant<TPayload> grant,
        DateTimeOffset createdWhen,
        TimeSpan? lifetime,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Attempts to retrieve a persisted grant from storage with the specified identifiers.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <typeparam name="TPayload">The type of the payload for the persisted grant.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the payload from the
    /// persisted grant.</returns>
    ValueTask<PersistedGrant<TPayload>?> GetOrDefaultAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Attempts to retrieve and consume a persisted grant from storage with the specified identifiers, if not already
    /// consumed.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <typeparam name="TPayload">The type of the payload for the persisted grant.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the payload from the
    /// persisted grant that this call consumed. The result is <c>null</c> when the grant does not exist, is not active
    /// or was already consumed, and also when a concurrent request consumed the grant first.</returns>
    ValueTask<PersistedGrant<TPayload>?> ConsumeOnceOrDefault<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Revokes a grant unless it is already revoked, whether or not it expired, and reports whether this call revoked
    /// it. A revocation that loses a concurrency race reads the grant again and retries a few times; it fails when
    /// every attempt loses.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant.</param>
    /// <param name="revokedWhen">The <see cref="DateTimeOffset"/> to set the revoked time to.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing <c>true</c> when
    /// this call revoked the grant. The result is <c>false</c> when the grant does not exist or is already revoked,
    /// including by a concurrent request.</returns>
    ValueTask<bool> SetRevokedOnceAsync(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        DateTimeOffset revokedWhen,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Revokes a session grant, together with every other grant issued under its session identifier, in one unit of
    /// work unless the session grant is already revoked, whether or not it expired, and returns the session grant when
    /// this call revoked it. A revocation that loses a concurrency race reads the grants again and retries a few times;
    /// it fails when every attempt loses.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted session grant.</param>
    /// <param name="revokedWhen">The <see cref="DateTimeOffset"/> to set the revoked time to.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <typeparam name="TPayload">The type of the payload for the session grant.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the session grant as
    /// this call revoked it, with the status <see cref="PersistedGrantStatus.Revoked"/> and the payload stored when it
    /// was revoked. The result is <c>null</c> when the grant does not exist, belongs to another tenant, or is already
    /// revoked, including by a concurrent request.</returns>
    ValueTask<PersistedGrant<TPayload>?> RevokeSessionOnceAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        DateTimeOffset revokedWhen,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Revokes a session grant as <c>RevokeSessionOnceAsync</c> does, and dispatches the jobs the factory creates for
    /// the session grant as this attempt revokes it, in the unit of work of each attempt before its save, so they
    /// commit with the revocation or not at all.
    /// </summary>
    /// <remarks>
    /// A session grant whose payload cannot be read is still revoked, the factory is not called, and the result is
    /// <c>null</c>. The factory may run more than once, so it decides from its argument only.
    /// </remarks>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted session grant.</param>
    /// <param name="revokedWhen">The <see cref="DateTimeOffset"/> to set the revoked time to.</param>
    /// <param name="createJobsAsync">The function that receives the session grant as this attempt revokes it and
    /// returns the jobs that follow the revocation.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <typeparam name="TPayload">The type of the payload for the session grant.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the session grant as
    /// this call revoked it, or <c>null</c> when the grant does not exist, belongs to another tenant, is already
    /// revoked or has a payload that cannot be read.</returns>
    // See ADR-1558.
    ValueTask<PersistedGrant<TPayload>?> RevokeSessionOnceAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        DateTimeOffset revokedWhen,
        Func<
            PersistedGrant<TPayload>,
            CancellationToken,
            ValueTask<IReadOnlyList<IDispatchJob>>
        > createJobsAsync,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Revokes a grant if it is still active and reports whether this call revoked it.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant.</param>
    /// <param name="revokedWhen">The <see cref="DateTimeOffset"/> to set the revoked time to.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing <c>true</c> if this
    /// call revoked the grant. The result is <c>false</c> when the grant does not exist or is not active, including
    /// when a concurrent request spent or revoked it first. A concurrent write that leaves the grant active is read
    /// again; the call fails when every attempt loses.</returns>
    ValueTask<bool> TryRevokeOnceAsync(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        DateTimeOffset revokedWhen,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Revokes the replaced grant if it is still active, marks it consumed, and stores the specified grant in the same
    /// unit of work, so the replacement exists only if this call revoked the grant it replaces.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="replacedGrantId">Contains the identifiers of the persisted grant to revoke.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant to store.</param>
    /// <param name="grant">Contains the payload of the persisted grant to store.</param>
    /// <param name="createdWhen">The <see cref="DateTimeOffset"/> when the grant to store was created, which is also
    /// when the replaced grant is revoked.</param>
    /// <param name="lifetime">The optional lifetime of the persisted grant to store. If <c>null</c>, the grant does not
    /// expire.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <typeparam name="TPayload">The type of the payload for the persisted grant.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the opaque,
    /// server-generated public identifier of the stored grant. The result is <c>null</c>, and nothing is stored, when
    /// the replaced grant does not exist or is not active, including when a concurrent request spent or revoked it
    /// first. A concurrent write that leaves the replaced grant active is read again; the call fails when every attempt
    /// loses.</returns>
    /// <exception cref="InvalidOperationException">The specified grant is not active.</exception>
    ValueTask<string?> ReplaceOnceOrDefault<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId replacedGrantId,
        PersistedGrantId grantId,
        PersistedGrant<TPayload> grant,
        DateTimeOffset createdWhen,
        TimeSpan? lifetime,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Stores the grant in the refresh-token rotation family it names if a grant of that family is still active, in one
    /// unit of work that also updates every active grant of the family, so a concurrent revocation of the family either
    /// prevents the store or, when it reads the family again, revokes the stored grant too.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant to store.</param>
    /// <param name="grant">Contains the payload of the persisted grant to store, and the family it joins.</param>
    /// <param name="createdWhen">The <see cref="DateTimeOffset"/> when the grant to store was created.</param>
    /// <param name="lifetime">The optional lifetime of the persisted grant to store. If <c>null</c>, the grant does not
    /// expire.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <typeparam name="TPayload">The type of the payload for the persisted grant.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the opaque,
    /// server-generated public identifier of the stored grant. The result is <c>null</c>, and nothing is stored, when
    /// no grant of the family is active. A concurrent write to a grant of the family is read again; the call fails when
    /// every attempt loses.</returns>
    /// <exception cref="InvalidOperationException">The specified grant is not active.</exception>
    /// <exception cref="ArgumentException">The specified grant names no refresh-token rotation family.</exception>
    ValueTask<string?> AddToRefreshTokenLineageOrDefault<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        PersistedGrant<TPayload> grant,
        DateTimeOffset createdWhen,
        TimeSpan? lifetime,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Revokes every active grant belonging to the specified refresh-token rotation family. Used by refresh-token reuse
    /// detection to revoke the whole family when a replayed token is presented, and by the revocation endpoint to
    /// revoke the family of the refresh token it is given.
    /// </summary>
    /// <remarks>
    /// A revocation that loses a concurrency race with another write to a grant of the family, such as a rotation that
    /// commits in between, reads the family again and retries a few times, so a grant added concurrently is revoked
    /// too. It fails when every attempt loses.
    /// </remarks>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="refreshTokenLineageId">The opaque identifier of the refresh-token rotation family to
    /// revoke.</param>
    /// <param name="revokedWhen">The <see cref="DateTimeOffset"/> to set the revoked time to.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the number of grants
    /// that were revoked.</returns>
    ValueTask<long> RevokeByRefreshTokenLineageAsync(
        OpenIdContext openIdContext,
        string refreshTokenLineageId,
        DateTimeOffset revokedWhen,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Revokes every active grant that the filter selects, such as the grants of an end-user session, a subject, or a
    /// client.
    /// </summary>
    /// <remarks>
    /// A revocation that loses a concurrency race with another write to one of the selected grants, such as a rotation
    /// that commits in between, reads the selected grants again and retries a few times, so a grant added concurrently
    /// is revoked too. It fails when every attempt loses.
    /// </remarks>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="filter">The <see cref="GrantFilter"/> that selects the grants to revoke.</param>
    /// <param name="revokedWhen">The <see cref="DateTimeOffset"/> to set the revoked time to.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the number of grants
    /// that were revoked.</returns>
    /// <exception cref="ArgumentException">The filter sets no criterion.</exception>
    ValueTask<long> RevokeWhereAsync(
        OpenIdContext openIdContext,
        GrantFilter filter,
        DateTimeOffset revokedWhen,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Revokes every active grant that the filter selects as <c>RevokeWhereAsync</c> does, and dispatches the jobs in
    /// the unit of work of each attempt before its save, so they commit with the revocation or not at all.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="filter">The <see cref="GrantFilter"/> that selects the grants to revoke.</param>
    /// <param name="revokedWhen">The <see cref="DateTimeOffset"/> to set the revoked time to.</param>
    /// <param name="jobs">The jobs that follow the revocation.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the number of grants
    /// that were revoked.</returns>
    /// <exception cref="ArgumentException">The filter sets no criterion.</exception>
    // See ADR-1558.
    ValueTask<long> RevokeWhereAsync(
        OpenIdContext openIdContext,
        GrantFilter filter,
        DateTimeOffset revokedWhen,
        IReadOnlyList<IDispatchJob> jobs,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Updates the expiration of a grant if it is still active.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant.</param>
    /// <param name="expiresWhen">The <see cref="DateTimeOffset"/> to set the expiration time to.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    ValueTask UpdateExpirationAsync(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Changes the payload, and optionally the expiration, of a grant that is still active by applying a function to
    /// the grant as it is stored.
    /// </summary>
    /// <remarks>
    /// The change is applied to the grant as stored and is written under the concurrency token of that read. A write
    /// that loses a concurrency race reads the grant again and applies the function again, a few times; the call fails
    /// when every attempt loses. The function may therefore run more than once, so it decides from its argument only.
    /// </remarks>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant.</param>
    /// <param name="update">The function that receives the grant as stored and returns the change to apply, or
    /// <c>null</c> to leave the grant unchanged.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <typeparam name="TPayload">The type of the payload for the persisted grant.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing <c>true</c> if this
    /// call changed the grant. The result is <c>false</c> when the grant does not exist or is not active, in which case
    /// the function is not called, and when the function returns <c>null</c>.</returns>
    ValueTask<bool> UpdatePayloadAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        Func<PersistedGrant<TPayload>, PersistedGrantUpdate<TPayload>?> update,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Changes the payload of a grant that is active or expired, but not revoked, as <c>UpdatePayloadAsync</c> does,
    /// for a change that must land after the grant's lifetime has passed, such as the one-time redemption of an
    /// approved request whose delivery runs late.
    /// </summary>
    /// <remarks>
    /// The function may run more than once, so it decides from its argument only. The grant it receives has the status
    /// <see cref="PersistedGrantStatus.Active"/> or <see cref="PersistedGrantStatus.Expired"/>.
    /// </remarks>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant.</param>
    /// <param name="update">The function that receives the grant as stored and returns the change to apply, or
    /// <c>null</c> to leave the grant unchanged.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <typeparam name="TPayload">The type of the payload for the persisted grant.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing <c>true</c> if this
    /// call changed the grant. The result is <c>false</c> when the grant does not exist or is revoked, in which case
    /// the function is not called, and when the function returns <c>null</c>.</returns>
    ValueTask<bool> UpdatePayloadIncludingExpiredAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        Func<PersistedGrant<TPayload>, PersistedGrantUpdate<TPayload>?> update,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Changes the payload, and optionally the expiration, of a grant that is still active as <c>UpdatePayloadAsync</c>
    /// does, with a function that is asynchronous, and dispatches the jobs of the change in the unit of work of the
    /// attempt that writes it, before its save, so they commit with the change or not at all.
    /// </summary>
    /// <remarks>
    /// The function may run more than once, so it decides from its argument only.
    /// </remarks>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> instance associated with the current
    /// request.</param>
    /// <param name="grantId">Contains the identifiers of the persisted grant.</param>
    /// <param name="update">The function that receives the grant as stored and returns the change to apply, or
    /// <c>null</c> to leave the grant unchanged.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <typeparam name="TPayload">The type of the payload for the persisted grant.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing <c>true</c> if this
    /// call changed the grant. The result is <c>false</c> when the grant does not exist or is not active, in which case
    /// the function is not called, and when the function returns <c>null</c>.</returns>
    // See ADR-1558.
    ValueTask<bool> UpdatePayloadAsync<TPayload>(
        OpenIdContext openIdContext,
        PersistedGrantId grantId,
        Func<
            PersistedGrant<TPayload>,
            CancellationToken,
            ValueTask<PersistedGrantUpdate<TPayload>?>
        > update,
        CancellationToken cancellationToken
    );
}
