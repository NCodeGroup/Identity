// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using NCode.Buffers;
using NCode.Secrets.Keys;

namespace NCode.Identity.OpenId.Client.Authentication;

/// <summary>
/// Reads the shared secret of a client from its key ring.
/// </summary>
internal static class SharedSecretReader
{
    /// <summary>
    /// Reads the first <see cref="SymmetricSecretKey"/> of the credentials of the specified client, or of its key ring
    /// when it has no credentials, as a string.
    /// </summary>
    /// <param name="keyRingProvider">The <see cref="IClientKeyRingProvider"/> that provides the key ring.</param>
    /// <param name="registration">The client whose secret to read.</param>
    /// <exception cref="InvalidOperationException">The client has neither credentials nor a key ring, or they have no
    /// symmetric key.</exception>
    public static string ReadSecret(
        IClientKeyRingProvider keyRingProvider,
        ClientRegistration registration
    )
    {
        var keyRing = registration.KeyRing;
        var credentials = registration.Credentials;
        if (credentials is null && string.IsNullOrEmpty(keyRing))
            throw new InvalidOperationException(
                $"The client '{registration.ClientId}' has no key ring for its shared secret."
            );

        IEnumerable<SecretKey> keySource =
            credentials
            ?? (IEnumerable<SecretKey>)keyRingProvider.GetKeyRing(keyRing ?? string.Empty);
        var secretKey =
            keySource.OfType<SymmetricSecretKey>().FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"The key ring '{keyRing}' of the client '{registration.ClientId}' has no symmetric key."
            );

        using var buffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: true);
        IBufferWriter<byte> writer = buffer;
        secretKey.ExportPrivateKey(ref writer);

        return SecureEncoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
