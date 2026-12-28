// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Jose.Algorithms;

namespace NCode.Identity.OpenId.Settings;

/// <summary>
/// Classifies the registered algorithms that the algorithm settings (<c>*_alg_values_supported</c>,
/// <c>*_enc_values_supported</c>, and the client's <c>*_response_alg</c> / <c>*_response_enc</c> registrations) may
/// name. The server's advertised defaults and the values those settings accept are both derived from this one
/// classification, so they cannot drift apart. No setting names a compression algorithm: the server neither compresses
/// what it encrypts nor accepts a compressed JWT (<c>RFC 8725</c> §3.6).
/// </summary>
internal static class SettingAlgorithms
{
    /// <summary>
    /// Determines whether an algorithm can be offered through an algorithm setting. <c>none</c> (an unsigned JWS),
    /// <c>dir</c> (a shared key used directly as the content-encryption key), and <c>RSA1_5</c> (RSAES-PKCS1-v1_5 key
    /// encryption, which <c>RFC 8725</c> §3.2 says to avoid because of padding-oracle attacks) never are.
    /// </summary>
    /// <param name="algorithm">The registered algorithm.</param>
    /// <returns><see langword="true"/> when the algorithm can be offered; otherwise, <see langword="false"/>.</returns>
    public static bool IsSelectable(Algorithm algorithm) =>
        !string.IsNullOrEmpty(algorithm.Name)
        && !string.Equals(
            algorithm.Name,
            AlgorithmNames.DigitalSignature.None,
            StringComparison.Ordinal
        )
        && !string.Equals(
            algorithm.Name,
            AlgorithmNames.KeyManagement.Direct,
            StringComparison.Ordinal
        )
        // The default JOSE registry has neither none nor RSA1_5; this refuses one a host registers itself.
        // See NCodeGroup/Jose ADR-1282: https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1282-the-jose-library-implements-neither-none-nor-rsa1-5-and-a-failed-jwe-decryption-reveals-no-cause.md
        && !string.Equals(
            algorithm.Name,
            AlgorithmNames.KeyManagement.RsaPkcs1,
            StringComparison.Ordinal
        );

    /// <summary>
    /// Gets the selectable digital-signature algorithms keyed by an asymmetric key, in the order of the registered
    /// algorithms — the only kind a token that crosses a trust boundary (an ID token, a UserInfo response, an access
    /// token, a DPoP proof) is signed with.
    /// </summary>
    /// <param name="algorithms">The registered algorithms.</param>
    /// <returns>The names of the asymmetric signature algorithms that can be offered.</returns>
    public static IReadOnlyList<string> GetAsymmetricSignatureAlgorithms(
        IAlgorithmCollection algorithms
    )
    {
        var asymmetricAlgorithms = algorithms.GetAsymmetricSignatureAlgorithms();
        return GetSelectableNames(asymmetricAlgorithms);
    }

    /// <summary>
    /// Gets the selectable key-management algorithms keyed by an asymmetric key (RSA-OAEP or ECDH-ES), in the order of
    /// the registered algorithms — the only kind that encrypts to a party by its published public key. A response
    /// addressed to a client (an ID token or a UserInfo response) is encrypted to the client's public key, and a
    /// request object addressed to the server is encrypted to the server's; the shared-key alternatives would need a
    /// key both parties hold, which a client's registration does not establish.
    /// </summary>
    /// <param name="algorithms">The registered algorithms.</param>
    /// <returns>The names of the asymmetric key-management algorithms that can be offered.</returns>
    public static IReadOnlyList<string> GetAsymmetricKeyManagementAlgorithms(
        IAlgorithmCollection algorithms
    )
    {
        var asymmetricAlgorithms = algorithms.GetAsymmetricKeyManagementAlgorithms();
        return GetSelectableNames(asymmetricAlgorithms);
    }

    private static List<string> GetSelectableNames(IEnumerable<Algorithm> algorithms) =>
        [.. algorithms.Where(IsSelectable).Select(algorithm => algorithm.Name)];
}
