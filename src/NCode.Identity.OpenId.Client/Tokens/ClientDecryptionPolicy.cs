// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Jose.Algorithms;
using NCode.Secrets.Keys;

namespace NCode.Identity.OpenId.Client.Tokens;

/// <summary>
/// Provides the decryption policy shared by the validation of the JWTs the provider issues to the client: the
/// encryption algorithms the client registered for a kind of token and the keys that decrypt with them.
/// </summary>
internal static class ClientDecryptionPolicy
{
    /// <summary>
    /// Gets a value indicating whether the client registered encryption for the kind of token, which is the case when
    /// it registered at least one key management algorithm for it.
    /// </summary>
    public static bool IsEncryptionRegistered(ProviderJwtProfile profile) =>
        profile.KeyManagementAlgorithms is { Count: > 0 };

    /// <summary>
    /// Gets the key management algorithms the client registered that it may decrypt with, in the order of the
    /// registration. Only algorithms that use an asymmetric key are permitted, excluding <c>RSA1_5</c>, so the result
    /// is empty when the client registered no encryption.
    /// </summary>
    public static List<string> GetPermittedKeyManagementAlgorithms(
        IAlgorithmCollection algorithms,
        ProviderJwtProfile profile
    )
    {
        if (profile.KeyManagementAlgorithms is not { Count: > 0 } registered)
            return [];

        var asymmetricAlgorithms = algorithms.GetAsymmetricKeyManagementAlgorithms();
        var result = new List<string>();
        foreach (var code in registered)
        {
            if (
                !asymmetricAlgorithms.Any(algorithm =>
                    string.Equals(algorithm.Name, code, StringComparison.Ordinal)
                )
            )
                continue;

            // The OP encrypts only to a public key the client published, so a shared-key algorithm is never permitted,
            // and RSA1_5 is vulnerable to padding-oracle attacks (RFC 8725 §3.2) (ADR-1280). The default JOSE registry
            // has no RSA1_5; this refuses one a host registers itself.
            // See NCodeGroup/Jose ADR-1282: https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1282-the-jose-library-implements-neither-none-nor-rsa1-5-and-a-failed-jwe-decryption-reveals-no-cause.md
            if (
                string.Equals(code, AlgorithmNames.KeyManagement.RsaPkcs1, StringComparison.Ordinal)
            )
                continue;

            result.Add(code);
        }

        return result;
    }

    /// <summary>
    /// Gets the content encryption algorithms the client registered that it may decrypt with, in the order of the
    /// registration, or <c>A128CBC-HS256</c>, the registration default, when it listed none. The result is empty when
    /// the client registered no encryption.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The client lists content encryption algorithms but no key management algorithm.
    /// </exception>
    public static List<string> GetPermittedContentEncryptionAlgorithms(
        IAlgorithmCollection algorithms,
        ProviderJwtProfile profile
    )
    {
        if (!IsEncryptionRegistered(profile))
        {
            if (profile.ContentEncryptionAlgorithms is { Count: > 0 })
                throw new InvalidOperationException(
                    $"The client '{profile.Registration.ClientId}' lists {profile.EncryptionName} content encryption algorithms but no key management algorithm."
                );

            return [];
        }

        var configured = profile.ContentEncryptionAlgorithms;
        if (configured is not { Count: > 0 })
            configured = [AlgorithmNames.AuthenticatedEncryption.Aes128CbcHmacSha256];

        var result = new List<string>();
        foreach (var code in configured)
        {
            if (algorithms.TryGetAuthenticatedEncryptionAlgorithm(code, out _))
                result.Add(code);
        }

        return result;
    }

    /// <summary>
    /// Gets the keys that decrypt the tokens encrypted to the client: the asymmetric keys of its key ring, which the
    /// JWT validator selects by their <c>use</c> and the <c>alg</c> of the token.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The client has no key ring, or the key ring is not registered.
    /// </exception>
    public static List<SecretKey> GetDecryptionKeys(
        IClientKeyRingProvider keyRingProvider,
        ProviderJwtProfile profile
    )
    {
        var keyRing = profile.Registration.KeyRing;
        if (string.IsNullOrEmpty(keyRing))
            throw new InvalidOperationException(
                $"The client '{profile.Registration.ClientId}' registers {profile.EncryptionName} encryption but has no key ring."
            );

        var keys = keyRingProvider.GetKeyRing(keyRing);
        return [.. keys.OfType<AsymmetricSecretKey>()];
    }
}
