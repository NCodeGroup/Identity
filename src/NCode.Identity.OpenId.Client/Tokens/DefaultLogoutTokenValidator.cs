// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using NCode.Buffers;
using NCode.Identity.SharedState;
using NCode.Jose;
using NCode.Jose.Json;
using NCode.Jwt.Profiles;

namespace NCode.Identity.OpenId.Client.Tokens;

/// <summary>
/// Provides a default implementation of <see cref="ILogoutTokenValidator"/> that first decrypts an encrypted logout
/// token with the client's keys, then verifies its signature with the provider's signing keys, checks its claims
/// (OpenID Connect Back-Channel Logout 1.0 §2.6) and refuses a token whose <c>jti</c> is already recorded;
/// <see cref="TryRecordHandledAsync"/> records it.
/// </summary>
// See ADR-1274.
internal class DefaultLogoutTokenValidator(
    IProviderMetadataResolver metadataResolver,
    ProviderJwtValidator providerJwtValidator,
    IExpiringKeySet expiringKeySet
) : ILogoutTokenValidator
{
    private const string ReplayKeyPurpose = "logout_token_jti";

    private IProviderMetadataResolver MetadataResolver { get; } = metadataResolver;
    private ProviderJwtValidator ProviderJwtValidator { get; } = providerJwtValidator;
    private IExpiringKeySet ExpiringKeySet { get; } = expiringKeySet;

    /// <inheritdoc />
    public async ValueTask<LogoutTokenValidationResult> ValidateAsync(
        ClientRegistration registration,
        LogoutTokenValidationRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrEmpty(request.LogoutToken))
            return Fail(TokenValidationFailureCodes.InvalidToken, "The logout token is empty.");

        var metadata = await MetadataResolver.GetMetadataAsync(
            registration.Authority,
            cancellationToken
        );

        var issuer =
            metadata.Issuer
            ?? throw new OpenIdProviderException(
                "The discovery document of the provider lacks the issuer."
            );

        var jwtProfile = ProviderJwtProfile.ForLogoutToken(registration, metadata);
        var validation = await ProviderJwtValidator.ValidateAsync(
            request.LogoutToken,
            issuer,
            jwtProfile,
            cancellationToken
        );
        if (!validation.IsValid)
            return Fail(validation.FailureCode, validation.FailureReason);

        // NCode.Jose's logout token profile has checked the claims (OpenID Connect Back-Channel Logout 1.0 §2.6): a
        // 'sub', a 'sid' or both, each a non-empty string, a non-empty string 'jti', the back-channel logout event and
        // no 'nonce'.
        var decodedJwt = validation.DecodedJwt;
        var payload = decodedJwt.Payload;
        var sub = payload.TryGetProperty(JoseClaimNames.Payload.Sub, out var subElement)
            ? subElement.GetString()
            : null;
        var sid = decodedJwt.GetSessionId();
        var jti = payload.GetProperty(JoseClaimNames.Payload.Jti).GetString() ?? string.Empty;

        if (registration.BackchannelLogoutSessionRequired && sid is null)
            return Fail(
                TokenValidationFailureCodes.MissingRequiredClaim,
                "The logout token has no 'sid' claim, which the client requires."
            );

        if (!payload.TryGetPropertyNumericDate(JoseClaimNames.Payload.Exp, out var expiresAt))
            return Fail(
                TokenValidationFailureCodes.InvalidLifetime,
                "The logout token has no valid 'exp' claim."
            );

        var replayKey = CreateReplayKey(issuer, registration.ClientId, jti);
        if (await ExpiringKeySet.ContainsAsync(replayKey, cancellationToken))
            return Fail(
                TokenValidationFailureCodes.TokenReplayed,
                "The logout token has already been handled."
            );

        return new LogoutTokenValidationResult(payload, issuer, jti, expiresAt, sub, sid);
    }

    /// <inheritdoc />
    public ValueTask<bool> TryRecordHandledAsync(
        ClientRegistration registration,
        LogoutTokenValidationResult result,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(result);

        if (!result.IsValid)
            throw new ArgumentException(
                "Only a valid logout token can be recorded as handled.",
                nameof(result)
            );

        var replayKey = CreateReplayKey(result.Issuer, registration.ClientId, result.TokenId);
        return ExpiringKeySet.TryAddAsync(
            replayKey,
            result.ExpiresAt + ProviderJwtValidator.ClockSkew,
            cancellationToken
        );
    }

    private static string CreateReplayKey(string issuer, string clientId, string jti)
    {
        var material = string.Create(
            CultureInfo.InvariantCulture,
            $"{issuer.Length}:{issuer}{clientId.Length}:{clientId}{jti}"
        );

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        var materialBytes = SecureEncoding.UTF8.GetBytes(material);
        SHA256.HashData(materialBytes, digest);

        return ReplayKeyPurpose
            + ":"
            + BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.HexLower);
    }

    private static LogoutTokenValidationResult Fail(string failureCode, string reason) =>
        new(failureCode, reason);
}
