// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.Protection;

namespace NCode.Identity.OpenId.Persistence.Stores;

/// <summary>
/// Provides an abstraction to read and rewrite the protected value of the persisted secrets of an owner. Key material
/// is immutable, so the only member that changes is the envelope that protects the same material, which a rewrap
/// replaces with an envelope under another master key.
/// </summary>
// See ADR-1407.
[PublicAPI]
public interface ISecretEnvelopeStore : IStore
{
    /// <summary>
    /// Gets a single page of the protected values of the secrets that an owner holds, ordered by their surrogate
    /// identifier, using keyset (cursor) pagination. A tenant owner holds the secrets of the tenant, of its clients, of
    /// its resource servers and of its connections; any other owner type, the platform included, holds none.
    /// </summary>
    /// <param name="owner">The <see cref="SecretOwner"/> whose secrets are read.</param>
    /// <param name="valuePrefixes">The texts that a protected value must start with to be returned, so that only the
    /// values under the requested master keys leave the database. They must all have the same length.</param>
    /// <param name="page">The <see cref="PageRequest"/> describing the pagination window (cursor and limit).</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the page and the
    /// cursor for the next page.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="valuePrefixes"/> is empty or holds prefixes of
    /// different lengths.</exception>
    // See ADR-1407.
    ValueTask<PagedResult<PersistedProtectedValue>> GetPageAsync(
        SecretOwner owner,
        IReadOnlyCollection<string> valuePrefixes,
        PageRequest page,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Replaces the protected value of a secret and marks the secrets of the record that owns it as changed, so every
    /// replica reloads them.
    /// </summary>
    /// <param name="value">The value to write, carrying the concurrency token it was read with.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing
    /// <see langword="true"/> when the value was written, or <see langword="false"/> when the secret does not
    /// exist.</returns>
    /// <exception cref="StoreConcurrencyException">Thrown when the secret was modified since the value was
    /// read.</exception>
    ValueTask<bool> UpdateAsync(PersistedProtectedValue value, CancellationToken cancellationToken);
}
