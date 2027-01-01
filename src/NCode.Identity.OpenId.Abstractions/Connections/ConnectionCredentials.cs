// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Secrets.Keys;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains the unprotected credentials of a connection for one use: a shared secret as a
/// <see cref="SymmetricSecretKey"/> whose bytes are the secret's UTF-8 octets, and a key pair as its private key. The
/// caller uses them for one request to the provider and disposes this instance; it keeps none of them.
/// </summary>
/// <param name="keys">The credentials, in the order in which they are preferred.</param>
// See ADR-1563.
[PublicAPI]
public sealed class ConnectionCredentials(IEnumerable<SecretKey> keys) : IDisposable
{
    /// <summary>
    /// Gets the credentials, in the order in which they are preferred. It is empty when the connection has no usable
    /// credential.
    /// </summary>
    public IReadOnlyList<SecretKey> Keys { get; } = [.. keys];

    /// <summary>
    /// Disposes each credential that holds a resource.
    /// </summary>
    public void Dispose()
    {
        foreach (var key in Keys)
        {
            (key as IDisposable)?.Dispose();
        }
    }
}
