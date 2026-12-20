// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Jose;
using NCode.Jwt.Profiles;
using NCode.Jwt.Validation;

namespace NCode.Identity.OpenId.Client.Tokens;

/// <summary>
/// Describes a kind of JWT that the provider issues to the client: the signature and encryption algorithms the client
/// registered for it, the signature algorithms the provider advertises for it, the requirements of its <c>typ</c> and
/// claims, and the names that failure reasons use for it. <see cref="ProviderJwtValidator"/> validates a token against
/// it.
/// </summary>
// See ADR-1301.
internal sealed record ProviderJwtProfile
{
    private static TimeSpan LogoutTokenMaxLifetime { get; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Gets the <c>typ</c> requirement of a logout token: a token that carries a <c>typ</c> must be typed
    /// <c>logout+jwt</c>, so that a token typed <c>JWT</c>, such as an ID token, is never taken for one (OpenID Connect
    /// Back-Channel Logout 1.0 §4.1), and a token without one satisfies it.
    /// </summary>
    private static TokenTypeRequirement LogoutTokenType { get; } =
        new([JoseTokenTypes.LogoutJwt]) { RequireTokenType = false };

    /// <summary>
    /// Gets the <c>typ</c> requirement of a signed UserInfo response: a response that carries a <c>typ</c> must be
    /// typed <c>JWT</c>, so that a token of another type, such as a logout token, is never taken for one, and a
    /// response without one satisfies it.
    /// </summary>
    private static TokenTypeRequirement UserInfoTokenType { get; } =
        new([JoseTokenTypes.Jwt]) { RequireTokenType = false };

    /// <summary>
    /// Gets the client registration the token is issued to.
    /// </summary>
    public required ClientRegistration Registration { get; init; }

    /// <summary>
    /// Gets the name of the token in failure reasons, such as <c>ID token</c>.
    /// </summary>
    public required string TokenName { get; init; }

    /// <summary>
    /// Gets the name of the token's signing registration in failure reasons, such as <c>ID-token</c>.
    /// </summary>
    public required string SigningName { get; init; }

    /// <summary>
    /// Gets the name of the token's encryption registration in failure reasons, such as <c>ID-token</c>.
    /// </summary>
    public required string EncryptionName { get; init; }

    /// <summary>
    /// Gets the signature algorithms the client registered for the token; <see langword="null"/> or empty adds no
    /// client restriction.
    /// </summary>
    public IReadOnlyList<string>? SigningAlgorithms { get; init; }

    /// <summary>
    /// Gets the signature algorithms the provider advertises for the token; <see langword="null"/> or empty adds no
    /// provider restriction.
    /// </summary>
    public IReadOnlyList<string>? AdvertisedSigningAlgorithms { get; init; }

    /// <summary>
    /// Gets the key management algorithms the client registered for the token; <see langword="null"/> or empty means
    /// the client registered no encryption for it.
    /// </summary>
    public IReadOnlyList<string>? KeyManagementAlgorithms { get; init; }

    /// <summary>
    /// Gets the content encryption algorithms the client registered for the token.
    /// </summary>
    public IReadOnlyList<string>? ContentEncryptionAlgorithms { get; init; }

    /// <summary>
    /// Gets the action that adds the token's claim requirements to the validation parameters, given the issuer
    /// identifier of the provider: the <c>typ</c>, issuer, audience, lifetime and claim checks of its kind and the
    /// checks of its request.
    /// </summary>
    public required Action<JwtValidationParameters, string> AddRequirements { get; init; }

    /// <summary>
    /// Gets the profile of an ID token (OpenID Connect Core 1.0 §3.1.3.7). NCode.Jose's ID token profile checks its
    /// claims against the request: the nonce, the maximum age, and the hashes of the access token and the authorization
    /// code. The <c>s_hash</c> check of the request's state is the client's own, since the profile has none.
    /// </summary>
    public static ProviderJwtProfile ForIdToken(
        ClientRegistration registration,
        OpenIdProviderMetadata metadata,
        IdTokenValidationRequest request
    ) =>
        CreateWithIdTokenAlgorithms(
            registration,
            metadata,
            tokenName: "ID token",
            signingName: "ID-token",
            addRequirements: (parameters, issuer) =>
                AddIdTokenRequirements(parameters, issuer, registration.ClientId, request)
        );

    /// <summary>
    /// Gets the profile of a logout token (OpenID Connect Back-Channel Logout 1.0 §2.6), which is signed and encrypted
    /// as the client's ID tokens are and lives at most ten minutes. NCode.Jose's logout token profile checks its
    /// claims; it accepts an untyped token, because the specification only recommends the <c>logout+jwt</c> type.
    /// </summary>
    public static ProviderJwtProfile ForLogoutToken(
        ClientRegistration registration,
        OpenIdProviderMetadata metadata
    ) =>
        CreateWithIdTokenAlgorithms(
            registration,
            metadata,
            tokenName: "logout token",
            signingName: "logout-token",
            addRequirements: (parameters, issuer) =>
                parameters
                    .ValidateLogoutToken(
                        issuer,
                        registration.ClientId,
                        static options => options.AllowUntypedToken = true
                    )
                    .AddRequirement(LogoutTokenType)
                    .ValidateTokenLifetime(static options =>
                    {
                        options.RequireIssuedAt = true;
                        options.MaxLifetime = LogoutTokenMaxLifetime;
                    })
        );

    /// <summary>
    /// Gets the profile of a UserInfo response (OpenID Connect Core 1.0 §5.3.2). It is a JWT only when the client
    /// registered UserInfo signing; a signed response needs no lifetime claims but honors the ones it carries.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The client registers UserInfo encryption without UserInfo signing, or content encryption algorithms without a
    /// key management algorithm.
    /// </exception>
    public static ProviderJwtProfile ForUserInfo(
        ClientRegistration registration,
        OpenIdProviderMetadata metadata
    )
    {
        var encrypted = registration.UserInfoKeyManagementAlgorithms is { Count: > 0 };
        if (!encrypted && registration.UserInfoContentEncryptionAlgorithms is { Count: > 0 })
            throw new InvalidOperationException(
                $"The client '{registration.ClientId}' lists UserInfo content encryption algorithms but no key management algorithm."
            );

        // A JWE that encloses no signature is never accepted, because anyone holding the client's public key can
        // produce one (ADR-1301).
        if (encrypted && registration.UserInfoSigningAlgorithms is not { Count: > 0 })
            throw new InvalidOperationException(
                $"The client '{registration.ClientId}' registers UserInfo encryption without UserInfo signing; an encrypted UserInfo response must be a Nested JWT."
            );

        return new ProviderJwtProfile
        {
            Registration = registration,
            TokenName = "UserInfo response",
            SigningName = "UserInfo",
            EncryptionName = "UserInfo",
            SigningAlgorithms = registration.UserInfoSigningAlgorithms,
            AdvertisedSigningAlgorithms = metadata.UserInfoSigningAlgValuesSupported,
            KeyManagementAlgorithms = registration.UserInfoKeyManagementAlgorithms,
            ContentEncryptionAlgorithms = registration.UserInfoContentEncryptionAlgorithms,
            AddRequirements = (parameters, issuer) =>
                parameters
                    .AddRequirement(UserInfoTokenType)
                    .ValidateIssuer(issuer)
                    .ValidateAudience(registration.ClientId)
                    .ValidateTokenLifetime(static options => options.RequireExpirationTime = false),
        };
    }

    /// <summary>
    /// Creates the profile of a token that the provider signs and encrypts as it does the client's ID tokens, with the
    /// ID-token signature and encryption algorithms that the client registered, the ID-token signature algorithms that
    /// the provider advertises and the <c>ID-token</c> name of the encryption registration in failure reasons. The
    /// ID-token and logout-token profiles both take these values from here, so the two keep one signature and
    /// encryption policy. The caller gives the token's name and the name of its signing registration in failure
    /// reasons, and the action that adds its requirements.
    /// </summary>
    private static ProviderJwtProfile CreateWithIdTokenAlgorithms(
        ClientRegistration registration,
        OpenIdProviderMetadata metadata,
        string tokenName,
        string signingName,
        Action<JwtValidationParameters, string> addRequirements
    ) =>
        new()
        {
            Registration = registration,
            TokenName = tokenName,
            SigningName = signingName,
            EncryptionName = "ID-token",
            SigningAlgorithms = registration.IdTokenSigningAlgorithms,
            AdvertisedSigningAlgorithms = metadata.IdTokenSigningAlgValuesSupported,
            KeyManagementAlgorithms = registration.IdTokenKeyManagementAlgorithms,
            ContentEncryptionAlgorithms = registration.IdTokenContentEncryptionAlgorithms,
            AddRequirements = addRequirements,
        };

    /// <summary>
    /// Adds the requirements of an ID token to the validation parameters: NCode.Jose's ID token profile for the issuer
    /// and the client, which checks the token's nonce, maximum age and the hashes of the access token and the
    /// authorization code against the request, and the client's own <c>s_hash</c> requirement. The <c>s_hash</c>
    /// requirement is added only when the request has a state: a token that carries an <c>s_hash</c> that doesn't hash
    /// the state then fails with <see cref="TokenValidationFailureCodes.InvalidStateHash"/>, and a token without one
    /// satisfies it.
    /// </summary>
    private static void AddIdTokenRequirements(
        JwtValidationParameters parameters,
        string issuer,
        string clientId,
        IdTokenValidationRequest request
    )
    {
        parameters.ValidateIdToken(
            issuer,
            clientId,
            options =>
            {
                options.Nonce = request.Nonce;
                options.MaxAge = request.MaxAge;
                options.AccessToken = NullIfEmpty(request.AccessToken);
                options.AuthorizationCode = NullIfEmpty(request.AuthorizationCode);
            }
        );

        if (string.IsNullOrEmpty(request.State))
            return;

        var stateHash = new TokenHashRequirement(
            JoseClaimNames.Payload.SHash,
            request.State,
            TokenValidationFailureCodes.InvalidStateHash
        )
        {
            RequireClaim = false,
        };
        parameters.AddRequirement(stateHash);
    }

    /// <summary>
    /// Returns <paramref name="value"/>, or <see langword="null"/> when it is <see langword="null"/> or empty. The ID
    /// token profile checks the <c>at_hash</c> or <c>c_hash</c> claim against the access token or the authorization
    /// code it is given, so an empty value of the request becomes <see langword="null"/> and the profile skips that
    /// check.
    /// </summary>
    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
