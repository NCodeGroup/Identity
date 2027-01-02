// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Persistence.Stores;

/// <summary>
/// Provides an abstraction for a store which persists <see cref="PersistedConnection"/> instances. Lookups see a
/// connection added earlier in the same unit of work.
/// </summary>
[PublicAPI]
public interface IConnectionStore : IStore<PersistedConnection>
{
    /// <summary>
    /// Gets a single page of the summary projections of the tenant's connections, enabled or not, ordered by their
    /// surrogate identifier, using keyset (cursor) pagination. The result reads no settings document and no secret, and
    /// it reads the database, so it omits a connection added earlier in the same unit of work.
    /// </summary>
    /// <param name="page">The <see cref="PageRequest"/> describing the pagination window (cursor and limit).</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the page and the
    /// cursor for the next page.</returns>
    ValueTask<PagedResult<ConnectionSummaryProjection>> GetSummaryProjectionPageAsync(
        PageRequest page,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gets every connection of the tenant, enabled or not, ordered by <see cref="PersistedConnection.Name"/>
    /// ordinally. The result includes a connection added earlier in the same unit of work. Each connection carries its
    /// secrets, so a reader that uses none reads projections instead.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// connections.</returns>
    ValueTask<IReadOnlyList<PersistedConnection>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Gets the configuration projections of every connection of the tenant, enabled or not, ordered by
    /// <see cref="ConnectionConfigurationProjection.Name"/> ordinally. The result reads no secret, and it reads the
    /// database, so it omits a connection added earlier in the same unit of work.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// projections.</returns>
    ValueTask<IReadOnlyList<ConnectionConfigurationProjection>> GetConfigurationProjectionsAsync(
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gets the sign-in projections of the tenant's enabled connections, optionally limited to a set of names, ordered
    /// by <see cref="ConnectionSignInProjection.Name"/> ordinally. Names are matched case-insensitively, as the
    /// connection store compares them. The result reads no secret, and it reads the database, so it omits a connection
    /// added earlier in the same unit of work.
    /// </summary>
    /// <param name="names">The names to limit the result to, or <see langword="null"/> for every enabled connection; an
    /// empty set matches no connection.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// projections.</returns>
    ValueTask<IReadOnlyList<ConnectionSignInProjection>> GetEnabledSignInProjectionsAsync(
        IReadOnlyCollection<string>? names,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Attempts to get the sign-in projection of a connection, enabled or not, by its opaque identifier. The result
    /// reads no secret, and it reads the database, so it omits a connection added earlier in the same unit of work.
    /// </summary>
    /// <param name="connectionId">The opaque identifier of the connection.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="ConnectionSignInProjection"/> if the connection was found; otherwise <c>null</c>.</returns>
    ValueTask<ConnectionSignInProjection?> GetSignInProjectionOrDefaultAsync(
        string connectionId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Attempts to get the sign-in projection of a connection, enabled or not, by its name, compared
    /// case-insensitively. The result reads no secret, and it reads the database, so it omits a connection added
    /// earlier in the same unit of work.
    /// </summary>
    /// <param name="name">The name of the connection.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="ConnectionSignInProjection"/> if the connection was found; otherwise <c>null</c>.</returns>
    ValueTask<ConnectionSignInProjection?> GetSignInProjectionByNameOrDefaultAsync(
        string name,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gets the summary projections of the tenant's connections whose strategy is the named one, enabled or not,
    /// ordered by <see cref="ConnectionSummaryProjection.Name"/> ordinally. The result reads no settings document and
    /// no secret, and it reads the database, so it omits a connection added earlier in the same unit of work.
    /// </summary>
    /// <param name="strategy">The name of the strategy, compared ordinally.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// projections.</returns>
    ValueTask<IReadOnlyList<ConnectionSummaryProjection>> GetSummaryProjectionsByStrategyAsync(
        string strategy,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Attempts to get a <see cref="PersistedConnection"/> from the store by its opaque identifier. The lookup sees a
    /// connection added earlier in the same unit of work.
    /// </summary>
    /// <param name="connectionId">The opaque identifier of the connection.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="PersistedConnection"/> if found; otherwise <c>null</c>.</returns>
    ValueTask<PersistedConnection?> GetOrDefaultAsync(
        string connectionId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Attempts to get a <see cref="PersistedConnection"/> from the store by its name, compared case-insensitively. The
    /// lookup sees a connection added earlier in the same unit of work.
    /// </summary>
    /// <param name="name">The name of the connection.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="PersistedConnection"/> if found; otherwise <c>null</c>.</returns>
    ValueTask<PersistedConnection?> GetByNameOrDefaultAsync(
        string name,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Updates the JSON settings of an existing connection, enforcing optimistic concurrency against the settings
    /// concurrency token and bumping it on success.
    /// </summary>
    /// <param name="persistedConnectionSettings">The <see cref="PersistedConnectionSettings"/> to update.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    ValueTask UpdateSettingsAsync(
        PersistedConnectionSettings persistedConnectionSettings,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Removes a connection from the store together with its secrets and every role assignment at its resource node.
    /// </summary>
    /// <param name="connectionId">The opaque identifier of the connection to remove.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    ValueTask RemoveAsync(string connectionId, CancellationToken cancellationToken);

    /// <summary>
    /// Attempts to get the collection of secrets owned by a connection.
    /// </summary>
    /// <param name="connectionId">The opaque identifier of the connection.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="PersistedConnectionSecrets"/> if the connection was found; otherwise <c>null</c>.</returns>
    ValueTask<PersistedConnectionSecrets?> GetSecretsOrDefaultAsync(
        string connectionId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Attempts to get a single secret owned by a connection.
    /// </summary>
    /// <param name="connectionId">The opaque identifier of the connection.</param>
    /// <param name="secretId">The opaque identifier of the secret.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="PersistedConnectionSecret"/> if found; otherwise <c>null</c>.</returns>
    ValueTask<PersistedConnectionSecret?> GetSecretOrDefaultAsync(
        string connectionId,
        string secretId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Attempts to get a projection of the secrets of a connection, with their metadata, the oldest first. The result
    /// carries no secret's value, and it reads the database, so it omits a secret added earlier in the same unit of
    /// work.
    /// </summary>
    /// <param name="connectionId">The opaque identifier of the connection.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="ConnectionSecretsProjection"/> if the connection was found; otherwise <c>null</c>.</returns>
    ValueTask<ConnectionSecretsProjection?> GetSecretsProjectionOrDefaultAsync(
        string connectionId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Attempts to get a projection of one secret of a connection, with its metadata. The result carries no value of
    /// the secret, and it reads the database, so it omits a secret added earlier in the same unit of work.
    /// </summary>
    /// <param name="connectionId">The opaque identifier of the connection.</param>
    /// <param name="secretId">The identifier of the secret.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="SecretMetadataProjection"/> if found; otherwise <c>null</c>.</returns>
    ValueTask<SecretMetadataProjection?> GetSecretProjectionOrDefaultAsync(
        string connectionId,
        string secretId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Adds a secret to a connection and bumps the connection's secrets concurrency token.
    /// </summary>
    /// <param name="connectionId">The opaque identifier of the connection.</param>
    /// <param name="persistedSecret">The <see cref="PersistedSecret"/> to add.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    ValueTask AddSecretAsync(
        string connectionId,
        PersistedSecret persistedSecret,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Updates the metadata of an existing secret on a connection and bumps the connection's secrets concurrency token.
    /// Key material is immutable once generated.
    /// </summary>
    /// <param name="connectionId">The opaque identifier of the connection.</param>
    /// <param name="persistedSecret">The <see cref="PersistedSecret"/> whose metadata is updated.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    ValueTask UpdateSecretAsync(
        string connectionId,
        PersistedSecret persistedSecret,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Removes a secret from a connection and bumps the connection's secrets concurrency token.
    /// </summary>
    /// <param name="connectionId">The opaque identifier of the connection.</param>
    /// <param name="secretId">The opaque identifier of the secret to remove.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing <c>true</c> when a
    /// secret was removed; otherwise <c>false</c>.</returns>
    ValueTask<bool> RemoveSecretAsync(
        string connectionId,
        string secretId,
        CancellationToken cancellationToken
    );
}
