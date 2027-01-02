// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Jose.Algorithms;
using NCode.Jwt.Validation;

namespace NCode.Identity.OpenId.Client.Tokens;

/// <summary>
/// Validates a JWT that the provider issues to the client, such as an ID token, a logout token or a signed UserInfo
/// response: it decrypts the token with the client's keys when the client registered encryption for it, verifies its
/// signature with the provider's signing keys under the algorithms both sides permit, checks that each claim the JWE
/// header of an encrypted token replicates is the payload's, and checks the requirements that its
/// <see cref="ProviderJwtProfile"/> adds, such as its <c>typ</c>, issuer, audience, lifetime and claims. The caller
/// checks what no requirement covers, such as the subject a refreshed ID token must keep.
/// </summary>
// See ADR-1301.
internal class ProviderJwtValidator(
    IAlgorithmCollectionProvider algorithmCollectionProvider,
    IProviderKeySetResolver keySetResolver,
    IClientKeyRingProvider keyRingProvider,
    IJwtValidator jwtValidator
)
{
    /// <summary>
    /// The clock skew allowed when comparing a token's times with the current time.
    /// </summary>
    public static TimeSpan ClockSkew { get; } = TimeSpan.FromMinutes(5);

    private IAlgorithmCollectionProvider AlgorithmCollectionProvider { get; } =
        algorithmCollectionProvider;
    private IProviderKeySetResolver KeySetResolver { get; } = keySetResolver;
    private IClientKeyRingProvider KeyRingProvider { get; } = keyRingProvider;
    private IJwtValidator JwtValidator { get; } = jwtValidator;

    /// <summary>
    /// Validates a JWT that the provider issued to the client.
    /// </summary>
    /// <param name="token">The compact JWT.</param>
    /// <param name="issuer">The issuer identifier of the provider.</param>
    /// <param name="profile">The kind of token and how the client registered its protection.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The validated token, or the reason it is invalid.</returns>
    /// <exception cref="OpenIdProviderException">The provider's signing keys could not be retrieved.</exception>
    /// <exception cref="InvalidOperationException">The client's registration of the token's protection is inconsistent,
    /// or its key ring is missing.</exception>
    public async ValueTask<ProviderJwtValidationResult> ValidateAsync(
        string token,
        string issuer,
        ProviderJwtProfile profile,
        CancellationToken cancellationToken
    )
    {
        var registration = profile.Registration;
        var collection = AlgorithmCollectionProvider.Collection;

        var algorithms = ProviderSignaturePolicy.GetPermittedAlgorithms(
            collection,
            profile.SigningAlgorithms,
            profile.AdvertisedSigningAlgorithms
        );
        if (algorithms.Count == 0)
            return ProviderJwtValidationResult.Fail(
                TokenValidationFailureCodes.AlgorithmNotPermitted,
                $"No {profile.SigningName} signing algorithm is both permitted by the client and advertised by the provider."
            );

        var keyManagementAlgorithms = ClientDecryptionPolicy.GetPermittedKeyManagementAlgorithms(
            collection,
            profile
        );
        var contentEncryptionAlgorithms =
            ClientDecryptionPolicy.GetPermittedContentEncryptionAlgorithms(collection, profile);
        var encryptionRequired = ClientDecryptionPolicy.IsEncryptionRegistered(profile);
        if (
            encryptionRequired
            && (keyManagementAlgorithms.Count == 0 || contentEncryptionAlgorithms.Count == 0)
        )
            return ProviderJwtValidationResult.Fail(
                TokenValidationFailureCodes.AlgorithmNotPermitted,
                $"No {profile.EncryptionName} encryption algorithm that the client registered is permitted."
            );

        var signingKeysResolved = false;
        var parameters = new JwtValidationParameters
        {
            ClockSkew = ClockSkew,
            ValidSignatureAlgorithms = algorithms,
            ValidKeyManagementAlgorithms = keyManagementAlgorithms,
            ValidContentEncryptionAlgorithms = contentEncryptionAlgorithms,
            ValidCompressionAlgorithms = [],
            ResolveValidationKeysAsync = (jose, _, _, ct) =>
            {
                // The signing keys are resolved only for the enclosed JWS, which exists only after decryption, so a key
                // failure before this point is a decryption failure (ADR-1280).
                signingKeysResolved = true;
                return ProviderSignaturePolicy.ResolveKeysAsync(
                    KeySetResolver,
                    registration.Authority,
                    registration.Transport,
                    jose,
                    ct
                );
            },
        };
        profile.AddRequirements(parameters, issuer);

        // A JWE header that replicates 'iss', 'sub' or 'aud' must carry the payload's claim (RFC 7519 §5.3), so the
        // profile's issuer and audience checks hold for the header too (OpenID Connect Back-Channel Logout 1.0 §2.4).
        parameters.ValidateReplicatedClaims();

        if (encryptionRequired)
        {
            var decryptionKeys = ClientDecryptionPolicy.GetDecryptionKeys(KeyRingProvider, profile);
            parameters.UseDecryptionKeys(decryptionKeys);
        }

        var result = await JwtValidator.ValidateAsync(token, parameters, cancellationToken);

        if (!result.IsValid)
        {
            var exception = result.Exception;
            ProviderSignaturePolicy.RethrowProviderFailure(exception);

            if (exception is JwtDecodeException or JwtSecretKeyNotFoundException)
                return signingKeysResolved
                    ? ProviderJwtValidationResult.Fail(
                        TokenValidationFailureCodes.InvalidSignature,
                        $"The {profile.TokenName} signature could not be verified with the provider's signing keys."
                    )
                    : ProviderJwtValidationResult.Fail(
                        TokenValidationFailureCodes.DecryptionFailed,
                        $"The {profile.TokenName} could not be decrypted with the client's keys."
                    );

            return ProviderJwtValidationResult.Fail(
                result.FailureCode,
                $"The {profile.TokenName} is invalid: {exception.Message}"
            );
        }

        var encryptionHeader = result.DecodedJwt.EncryptionHeader;
        if (encryptionRequired && encryptionHeader is null)
            return ProviderJwtValidationResult.Fail(
                TokenValidationFailureCodes.InvalidToken,
                $"The {profile.TokenName} is not encrypted, but the client registered {profile.EncryptionName} encryption."
            );

        return ProviderJwtValidationResult.Success(result);
    }
}
