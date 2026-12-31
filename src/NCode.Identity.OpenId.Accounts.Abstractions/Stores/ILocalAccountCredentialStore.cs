// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Accounts.Stores;

/// <summary>
/// Reads and writes the credentials, such as second factors, of the local accounts of the ambient tenant.
/// </summary>
[PublicAPI]
public interface ILocalAccountCredentialStore : IStore
{
    /// <summary>
    /// Gets the credentials of a local account, ordered by their creation moment and then their identifier.
    /// </summary>
    /// <param name="localAccountId">The identifier of the local account.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// The <see cref="ValueTask"/> that represents the asynchronous operation, containing the credentials.
    /// </returns>
    ValueTask<IReadOnlyList<PersistedLocalAccountCredential>> GetByAccountAsync(
        string localAccountId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gets the credential of a kind that has an external identifier.
    /// </summary>
    /// <param name="kind">The kind of the credential.</param>
    /// <param name="externalId">The external identifier of the credential.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// The <see cref="ValueTask"/> that represents the asynchronous operation, containing the credential, or
    /// <c>null</c> when none has the identifier.
    /// </returns>
    ValueTask<PersistedLocalAccountCredential?> GetByExternalIdOrDefaultAsync(
        string kind,
        string externalId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Stages a new credential, protecting a non-empty <paramref name="secret"/> under the tenant's master key before
    /// it is staged.
    /// </summary>
    /// <param name="credential">The credential to add.</param>
    /// <param name="secret">The secret of the credential, or empty when it has none.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// The <see cref="ValueTask"/> that represents the asynchronous operation, containing <c>true</c> when the
    /// credential is staged, or <c>false</c>, without staging it, when its external identifier is taken for its kind.
    /// </returns>
    ValueTask<bool> AddAsync(
        PersistedLocalAccountCredential credential,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Stages the name, the last use, the failure count and the data of a credential under its concurrency token, so a
    /// save that loses fails as every store's concurrent save does.
    /// </summary>
    /// <param name="credential">The credential to update.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    ValueTask UpdateAsync(
        PersistedLocalAccountCredential credential,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Stages the removal of a credential.
    /// </summary>
    /// <param name="localAccountId">The identifier of the local account that holds the credential.</param>
    /// <param name="credentialId">The identifier of the credential.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// The <see cref="ValueTask"/> that represents the asynchronous operation, containing the credential that is staged
    /// for removal, or <c>null</c> when the account or the credential does not exist.
    /// </returns>
    ValueTask<PersistedLocalAccountCredential?> RemoveAsync(
        string localAccountId,
        string credentialId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Stages the removal of every credential of a local account.
    /// </summary>
    /// <param name="localAccountId">The identifier of the local account.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// The <see cref="ValueTask"/> that represents the asynchronous operation, containing the credentials it staged for
    /// removal.
    /// </returns>
    ValueTask<IReadOnlyList<PersistedLocalAccountCredential>> RemoveAllAsync(
        string localAccountId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Writes the unprotected secret of a credential.
    /// </summary>
    /// <param name="localAccountId">The identifier of the local account that holds the credential.</param>
    /// <param name="credentialId">The identifier of the credential.</param>
    /// <param name="destination">The writer that receives the secret.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>
    /// The <see cref="ValueTask"/> that represents the asynchronous operation, containing <c>true</c> when the secret
    /// is written, or <c>false</c> when the credential or its secret is missing.
    /// </returns>
    ValueTask<bool> RevealSecretAsync(
        string localAccountId,
        string credentialId,
        IBufferWriter<byte> destination,
        CancellationToken cancellationToken
    );
}
