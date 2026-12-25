// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Jose;
using NCode.Jose.Json;
using NCode.Jwt.Profiles;

namespace NCode.Identity.OpenId.Client.Tokens;

/// <summary>
/// Provides a default implementation of <see cref="ILogoutTokenValidator"/> that first decrypts an encrypted logout
/// token with the client's keys, then verifies its signature with the provider's signing keys, checks its claims
/// (OpenID Connect Back-Channel Logout 1.0 §2.6) and refuses a token whose <c>jti</c> has a record in the
/// <see cref="IRecordService"/>; <see cref="TryRecordHandledAsync"/> creates that record, once, until the token's
/// expiry plus the clock skew.
/// </summary>
// See ADR-1274.
internal class DefaultLogoutTokenValidator(
    IProviderMetadataResolver metadataResolver,
    ProviderJwtValidator providerJwtValidator,
    IRecordService recordService,
    IOptions<CoordinationHostOptions> hostOptions,
    TimeProvider timeProvider
) : ILogoutTokenValidator
{
    private const string ReplayKeyPurpose = "logout_token_jti";

    /// <summary>
    /// Contains the segment after the host's keyspace that holds the client's records.
    /// </summary>
    internal const string KeyspaceSegment = "client";

    private IProviderMetadataResolver MetadataResolver { get; } = metadataResolver;
    private ProviderJwtValidator ProviderJwtValidator { get; } = providerJwtValidator;
    private IRecordService RecordService { get; } = recordService;
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;
    private TimeProvider TimeProvider { get; } = timeProvider;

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
        var replayRecord = await RecordService.ReadAsync(
            replayKey,
            options: null,
            cancellationToken
        );
        if (replayRecord is not null)
            return Fail(
                TokenValidationFailureCodes.TokenReplayed,
                "The logout token has already been handled."
            );

        return new LogoutTokenValidationResult(payload, issuer, jti, expiresAt, sub, sid);
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryRecordHandledAsync(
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

        // A token that expires past the longest time to live is guarded for that long, which outlasts any real one.
        var clockSkew = ProviderJwtValidator.ClockSkew;
        var now = TimeProvider.GetUtcNow();
        var latestExpiry = now + TimeToLive.MaxDuration - clockSkew;
        var expiresAt = result.ExpiresAt < latestExpiry ? result.ExpiresAt : latestExpiry;
        if (!TimeToLive.TryCreateUntil(expiresAt, now, clockSkew, out var timeToLive))
            return false;

        var replayKey = CreateReplayKey(result.Issuer, registration.ClientId, result.TokenId);
        var lifetime = RecordLifetime.ForTimeToLive(timeToLive);
        var created = await RecordService.CreateAsync(
            replayKey,
            ReadOnlyMemory<byte>.Empty,
            lifetime,
            options: null,
            cancellationToken
        );
        return created.IsWritten;
    }

    /// <summary>
    /// Creates the coordination key of the replay record for one logout token.
    /// </summary>
    /// <param name="issuer">The issuer of the logout token.</param>
    /// <param name="clientId">The identifier of the client the logout token is for.</param>
    /// <param name="jti">The <c>jti</c> claim of the logout token.</param>
    /// <returns>
    /// A key in the host's keyspace, under the <c>client</c> segment, named by the SHA-256 digest of the issuer, client
    /// and <paramref name="jti"/>. The host options are read on use.
    /// </returns>
    private CoordinationKey CreateReplayKey(string issuer, string clientId, string jti)
    {
        var material = string.Create(
            CultureInfo.InvariantCulture,
            $"{issuer.Length}:{issuer}{clientId.Length}:{clientId}{jti}"
        );

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        var materialBytes = SecureEncoding.UTF8.GetBytes(material);
        SHA256.HashData(materialBytes, digest);
        var encodedDigest = BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.HexLower);

        // Built on use, so composing the validator never reads the host options.
        var options = HostOptions.Value;
        var keyspace = new Keyspace(
            options.Cluster,
            [.. options.KeyspaceSegments, KeyspaceSegment]
        );
        return keyspace.CreateKey(ReplayKeyPurpose, encodedDigest);
    }

    private static LogoutTokenValidationResult Fail(string failureCode, string reason) =>
        new(failureCode, reason);
}
