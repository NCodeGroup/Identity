// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Gives a connection strategy the credentials of a connection for one use. Each call reads the store and nothing is
/// kept between calls, so a rotation, an expiry or a deletion holds on the next request of every replica.
/// </summary>
// See ADR-1563 and ADR-1403.
[PublicAPI]
public interface IConnectionCredentialProvider
{
    /// <summary>
    /// Gets the credentials that the connection presents or signs with: its shared secrets and its key pairs that are
    /// not for encryption, each in its active window. The one that activated last comes first, so a rotation takes
    /// effect whatever the expiries are; the strategy takes the first that fits the connection's authentication method.
    /// </summary>
    /// <param name="connection">The connection whose credentials are read.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask{TResult}"/> that represents the asynchronous operation, containing the
    /// credentials, which the caller disposes. They are empty when the connection has none that is active.</returns>
    /// <exception cref="CryptographicException">A credential cannot be unprotected.</exception>
    ValueTask<ConnectionCredentials> GetActiveAsync(
        ResolvedConnection connection,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gets the keys that the connection decrypts with: its key pairs for encryption, each in its validity window, the
    /// one that activated last first. A retired key still decrypts what the provider encrypted to it, and so does one
    /// whose activation is still ahead.
    /// </summary>
    /// <param name="connection">The connection whose keys are read.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask{TResult}"/> that represents the asynchronous operation, containing the keys,
    /// which the caller disposes. They are empty when the connection has none that is valid.</returns>
    /// <exception cref="CryptographicException">A key cannot be unprotected.</exception>
    ValueTask<ConnectionCredentials> GetDecryptionKeysAsync(
        ResolvedConnection connection,
        CancellationToken cancellationToken
    );
}
