// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Jose.Algorithms;
using NCode.Jose.Credentials;
using NCode.Jose.DPoP;
using NCode.Jose.DPoP.Http.Nonces;
using NCode.Jose.JsonWebKeys;
using NCode.Secrets.Keys;

namespace NCode.Identity.OpenId.Client.ProofOfPossession;

/// <summary>
/// Chooses the DPoP signing key of a client for one operation: from the client's <c>DPoPKeyRing</c>, optionally pinned
/// by JWK thumbprint, and with an algorithm the provider advertises in <c>dpop_signing_alg_values_supported</c>. DPoP
/// is used whenever it is available and is required when the client registration demands it or a key is pinned (RFC
/// 9449).
/// </summary>
// See ADR-1286, design D7.
internal class DPoPKeyResolver(
    IClientKeyRingProvider keyRingProvider,
    IAlgorithmCollectionProvider algorithmCollectionProvider,
    ICredentialSelector credentialSelector,
    IJsonWebKeyProjectionCatalog jsonWebKeyProjectionCatalog,
    IDPoPProofService proofService,
    DPoPNonceStore nonceStore
)
{
    private static string[] DefaultPreferredAlgorithms { get; } =
    [
        AlgorithmNames.DigitalSignature.EcdsaSha256,
        AlgorithmNames.DigitalSignature.RsaSsaPssSha256,
        AlgorithmNames.DigitalSignature.EcdsaSha384,
        AlgorithmNames.DigitalSignature.RsaSsaPssSha384,
        AlgorithmNames.DigitalSignature.EcdsaSha512,
        AlgorithmNames.DigitalSignature.RsaSsaPssSha512,
    ];

    private IClientKeyRingProvider KeyRingProvider { get; } = keyRingProvider;
    private IAlgorithmCollectionProvider AlgorithmCollectionProvider { get; } =
        algorithmCollectionProvider;
    private ICredentialSelector CredentialSelector { get; } = credentialSelector;
    private IJsonWebKeyProjectionCatalog JsonWebKeyProjectionCatalog { get; } =
        jsonWebKeyProjectionCatalog;
    private IDPoPProofService ProofService { get; } = proofService;
    private DPoPNonceStore NonceStore { get; } = nonceStore;

    /// <summary>
    /// Resolves the DPoP key for the client, or <see langword="null"/> when DPoP is neither required nor available.
    /// </summary>
    public DPoPProofKey? Resolve(
        ClientRegistration registration,
        OpenIdProviderMetadata metadata,
        string? jwkThumbprint
    )
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(metadata);

        var id = registration.ClientId;
        var ring = registration.DPoPKeyRing;
        var authority = registration.Authority;
        var required = registration.DPoPBoundAccessTokens || jwkThumbprint is not null;

        if (string.IsNullOrEmpty(ring))
        {
            if (!required)
                return null;

            throw new InvalidOperationException(
                $"The client '{id}' must use DPoP but has no DPoP key ring."
            );
        }

        var keys = KeyRingProvider
            .GetKeyRing(ring)
            .OfType<AsymmetricSecretKey>()
            .Cast<SecretKey>()
            .ToList();
        if (keys.Count == 0)
            throw new InvalidOperationException(
                $"The DPoP key ring '{ring}' of the client '{id}' has no asymmetric key."
            );

        if (jwkThumbprint is not null)
        {
            keys = keys.Where(key =>
                {
                    var keyThumbprint = ComputeThumbprint(key);
                    return string.Equals(keyThumbprint, jwkThumbprint, StringComparison.Ordinal);
                })
                .ToList();
            if (keys.Count == 0)
                throw new InvalidOperationException(
                    $"The DPoP key ring '{ring}' of the client '{id}' has no key with the JWK thumbprint '{jwkThumbprint}'."
                );
        }

        var supported = metadata.DPoPSigningAlgValuesSupported;
        if (supported is null || supported.Count == 0)
        {
            if (!required)
                return null;

            throw new OpenIdProviderException(
                $"The client '{id}' must use DPoP, but the provider '{authority}' advertises no dpop_signing_alg_values_supported."
            );
        }

        var preferredAlgorithms = BuildPreferredAlgorithms(supported);
        if (
            !CredentialSelector.TryGetSigningCredentials(
                AlgorithmCollectionProvider.Collection,
                preferredAlgorithms,
                keys,
                out var credentials
            )
        )
        {
            if (!required)
                return null;

            throw new OpenIdProviderException(
                $"The provider '{authority}' advertises no DPoP signing algorithm that the key ring '{ring}' of the client '{id}' can use."
            );
        }

        var thumbprint =
            ComputeThumbprint(credentials.SecretKey)
            ?? throw new InvalidOperationException(
                $"The public key of the DPoP key '{credentials.SecretKey.KeyId}' cannot be exported as a JSON Web Key."
            );

        return new DPoPProofKey(
            ProofService,
            NonceStore,
            registration.ClientId,
            credentials,
            thumbprint
        );
    }

    private string? ComputeThumbprint(SecretKey key) =>
        JsonWebKeyProjectionCatalog.TryExportPublicKey(key, out var jwk)
            ? jwk.ComputeThumbprint()
            : null;

    private static List<string> BuildPreferredAlgorithms(List<string> supported)
    {
        var result = new List<string>();
        foreach (var algorithm in DefaultPreferredAlgorithms)
        {
            if (supported.Contains(algorithm, StringComparer.Ordinal))
                result.Add(algorithm);
        }

        foreach (var algorithm in supported)
        {
            if (
                !string.Equals(
                    algorithm,
                    AlgorithmNames.DigitalSignature.None,
                    StringComparison.Ordinal
                ) && !result.Contains(algorithm, StringComparer.Ordinal)
            )
                result.Add(algorithm);
        }

        return result;
    }
}
