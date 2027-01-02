// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Connections;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Messages;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.ResourceServers;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Authentication.Tokens;
using NCode.Identity.OpenId.Authentication.Tokens.Models;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.OpenId.Settings;
using NCode.Jose;
using NCode.Jose.Json;
using NCode.Jose.Replay;
using NCode.Jose.Time;
using NCode.Jwt.Claims;

namespace NCode.Identity.OpenId.Authentication.Endpoints.Token.JwtBearer;

/// <summary>
/// Provides the default implementation of <see cref="ITokenGrantHandler"/> for the OAuth 2.0 JWT bearer grant
/// (<see href="https://datatracker.ietf.org/doc/html/rfc7523">RFC 7523</see>). A confidential client presents an
/// assertion that a connection's upstream provider issued, and receives an access token for the principal the
/// assertion's subject resolves to. Every refusal of the assertion itself is answered with <c>invalid_grant</c> and one
/// description, so a caller learns nothing of the check that refused it; a refused subject keeps the description its
/// validation gives, under the same code. The reason reaches the log alone. The assertion is recorded as spent only
/// once every other check has passed.
/// </summary>
// See ADR-1565.
internal class DefaultJwtBearerGrantHandler(
    TimeProvider timeProvider,
    ITokenService tokenService,
    IPresentedTokenValidator presentedTokenValidator,
    IPrincipalResolver principalResolver,
    IClientScopeService clientScopeService,
    IReplayCache replayCache,
    ILogger<DefaultJwtBearerGrantHandler> logger
) : ITokenGrantHandler
{
    /// <summary>
    /// The one description every refusal of the assertion itself carries.
    /// </summary>
    private const string InvalidAssertionDescription = "The assertion is invalid.";

    /// <summary>
    /// The purpose that scopes the replay keys of assertion identifiers.
    /// </summary>
    private const string ReplayKeyPurpose = "jwt-bearer-assertion-jti";

    private TimeProvider TimeProvider { get; } = timeProvider;
    private ITokenService TokenService { get; } = tokenService;
    private IPresentedTokenValidator PresentedTokenValidator { get; } = presentedTokenValidator;
    private IPrincipalResolver PrincipalResolver { get; } = principalResolver;
    private IClientScopeService ClientScopeService { get; } = clientScopeService;
    private IReplayCache ReplayCache { get; } = replayCache;
    private ILogger<DefaultJwtBearerGrantHandler> Logger { get; } = logger;

    /// <inheritdoc />
    public IReadOnlySet<string> GrantTypes { get; } =
        new HashSet<string>(StringComparer.Ordinal) { OpenIdProtocol.GrantTypes.JwtBearer };

    /// <inheritdoc />
    public async ValueTask<IOpenIdResponse> HandleAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        ITokenRequest tokenRequest,
        ProofOfPossessionBinding proofOfPossessionBinding,
        CancellationToken cancellationToken
    )
    {
        // The token endpoint already authenticated the client and refused one without this grant type.
        if (!openIdClient.IsConfidential)
        {
            return Refuse(openIdContext, null, "public_client");
        }

        var assertion = tokenRequest.Assertion;
        if (string.IsNullOrEmpty(assertion))
        {
            return Refuse(openIdContext, null, "missing_assertion");
        }

        var presentedResult = await PresentedTokenValidator.ValidateAsync(
            openIdContext,
            openIdClient,
            assertion,
            OpenIdProtocol.TokenTypeIdentifiers.Jwt,
            PresentedTokenUses.Assertion,
            tokenRequest.Connection,
            cancellationToken
        );
        if (!presentedResult.IsValid)
        {
            var refusedConnectionName = presentedResult.Connection?.Name;
            return Refuse(openIdContext, refusedConnectionName, presentedResult.FailureReason);
        }

        var connection = presentedResult.Connection;
        var principal = presentedResult.Principal;
        var payload = presentedResult.Payload;
        var connectionName = connection.Name;

        var maxLifetime = openIdClient.Settings.GetValue(
            OpenIdSettingKeys.JwtBearerAssertionMaxLifetime
        );
        if (
            !payload.TryGetPropertyNumericDate(JoseClaimNames.Payload.Exp, out var expiresAt)
            || !IsLifetimeWithin(payload, expiresAt, maxLifetime)
        )
        {
            return Refuse(openIdContext, connectionName, "lifetime");
        }

        // A 'jti' names the assertion so it can be refused on replay (RFC 7523 §3).
        var jti = payload.GetStringOrNull(JoseClaimNames.Payload.Jti);
        var issuer = payload.GetStringOrNull(JoseClaimNames.Payload.Iss);
        if (string.IsNullOrEmpty(jti) || string.IsNullOrEmpty(issuer))
        {
            return Refuse(openIdContext, connectionName, "missing_jti_or_issuer");
        }

        var subjectId = openIdContext.GetSubjectId(principal);
        if (string.IsNullOrEmpty(subjectId))
        {
            return Refuse(openIdContext, connectionName, "missing_subject");
        }

        var principalId = await PresentedSubjects.ResolvePrincipalIdAsync(
            PrincipalResolver,
            openIdContext,
            connection,
            principal,
            subjectId,
            issuer,
            cancellationToken
        );

        var connectedSubject = PresentedSubjects.CreateConnectedSubject(
            openIdContext,
            connection,
            principal,
            principalId
        );

        var createdWhen = TimeProvider.GetUtcNowWithPrecisionInSeconds();
        var authenticationProperties = new AuthenticationProperties
        {
            IssuedUtc = ReadAuthTime(payload, createdWhen),
        };
        authenticationProperties.SetString(
            OpenIdConstants.AuthenticationPropertyItems.TenantId,
            openIdContext.Tenant.TenantId
        );

        var subjectAuthentication = SubjectAuthentication.Create(
            openIdContext,
            OpenIdProtocol.GrantTypes.JwtBearer,
            authenticationProperties,
            connectedSubject,
            principalId
        );

        var grant = new JwtBearerGrant { SubjectAuthentication = subjectAuthentication };
        var validateCommand = new ValidateTokenGrantCommand<JwtBearerGrant>(
            openIdContext,
            openIdClient,
            tokenRequest,
            grant
        );
        await openIdContext.Mediator.SendAsync(validateCommand, cancellationToken);

        var effectiveScopes = await ResolveScopesAsync(
            openIdContext,
            openIdClient,
            tokenRequest,
            payload,
            cancellationToken
        );

        // The assertion is spent only now, so a request that an earlier check refuses leaves it usable.
        var clockSkew = openIdClient.Settings.GetValue(OpenIdSettingKeys.ClockSkew);
        var retentionMargin = clockSkew > TimeSpan.Zero ? clockSkew : TimeSpan.Zero;
        var expiresWhen =
            expiresAt > DateTimeOffset.MaxValue - retentionMargin
                ? DateTimeOffset.MaxValue
                : expiresAt + retentionMargin;
        var replayKey = ReplayKey.Create(ReplayKeyPurpose, issuer, jti);
        var recorded = await ReplayCache.TryAddAsync(
            openIdContext.Tenant.TenantId,
            replayKey,
            expiresWhen,
            cancellationToken
        );
        if (!recorded)
        {
            return Refuse(openIdContext, connectionName, "replayed");
        }

        var securityTokenRequest = new CreateSecurityTokenRequest
        {
            CreatedWhen = createdWhen,
            GrantType = OpenIdProtocol.GrantTypes.JwtBearer,
            OriginalScopes = effectiveScopes,
            EffectiveScopes = effectiveScopes,
            Resources = tokenRequest.Resources,
            SubjectAuthentication = subjectAuthentication,
            Confirmation = proofOfPossessionBinding.Confirmation,
            ExtraPayloadClaims = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [ConnectionClaimTypes.Presented] = true,
            },
        };

        var accessToken = await TokenService.CreateAccessTokenAsync(
            openIdContext,
            openIdClient,
            securityTokenRequest,
            cancellationToken
        );

        var tokenResponse = TokenResponse.Create(openIdContext.Environment);
        tokenResponse.Scopes = [.. effectiveScopes];
        tokenResponse.AccessToken = accessToken.TokenValue;
        tokenResponse.ExpiresIn = accessToken.TokenLifetime.Duration;
        tokenResponse.TokenType = proofOfPossessionBinding.TokenType;
        return tokenResponse;
    }

    /// <summary>
    /// Refuses the assertion with <c>invalid_grant</c> and the one description, and logs why.
    /// </summary>
    /// <param name="openIdContext">The context that builds the error.</param>
    /// <param name="connectionName">The connection the assertion named, or <see langword="null"/> when none was
    /// resolved.</param>
    /// <param name="reason">The short reason that reaches the log alone.</param>
    /// <returns>The error response, with status 400.</returns>
    private IOpenIdResponse Refuse(
        OpenIdContext openIdContext,
        string? connectionName,
        string reason
    )
    {
        Logger.JwtBearerAssertionRefused(connectionName, reason);
        return openIdContext
            .ErrorFactory.InvalidGrant(InvalidAssertionDescription)
            .WithStatusCode(StatusCodes.Status400BadRequest);
    }

    /// <summary>
    /// Determines whether the assertion's lifetime, which runs from the earliest of its issued-at and not-before times
    /// to its expiry, is within the longest the connection allows.
    /// </summary>
    /// <param name="payload">The assertion's payload.</param>
    /// <param name="expiresAt">The assertion's expiry.</param>
    /// <param name="maxLifetime">The longest lifetime allowed.</param>
    /// <returns>
    /// <see langword="true"/> when the lifetime is within the limit; <see langword="false"/> when it is longer, or when
    /// the assertion names neither time, so there is no lifetime to measure.
    /// </returns>
    private static bool IsLifetimeWithin(
        JsonElement payload,
        DateTimeOffset expiresAt,
        TimeSpan maxLifetime
    )
    {
        DateTimeOffset? start = null;
        if (payload.TryGetPropertyNumericDate(JoseClaimNames.Payload.Iat, out var issuedAt))
        {
            start = issuedAt;
        }

        if (
            payload.TryGetPropertyNumericDate(JoseClaimNames.Payload.Nbf, out var notBefore)
            && (start is null || notBefore < start)
        )
        {
            start = notBefore;
        }

        return start is { } lifetimeStart && expiresAt - lifetimeStart <= maxLifetime;
    }

    /// <summary>
    /// Reads when the subject authenticated: the assertion's authentication time, else its issued-at time, and never
    /// later than the request.
    /// </summary>
    /// <param name="payload">The assertion's payload.</param>
    /// <param name="createdWhen">When the request was created.</param>
    /// <returns>The authentication time.</returns>
    private static DateTimeOffset ReadAuthTime(JsonElement payload, DateTimeOffset createdWhen)
    {
        DateTimeOffset? authTime = null;
        if (
            payload.TryGetPropertyNumericDate(
                JoseClaimNames.Payload.AuthTime,
                out var authenticatedAt
            )
        )
        {
            authTime = authenticatedAt;
        }
        else if (payload.TryGetPropertyNumericDate(JoseClaimNames.Payload.Iat, out var issuedAt))
        {
            authTime = issuedAt;
        }

        return authTime is { } value && value < createdWhen ? value : createdWhen;
    }

    /// <summary>
    /// Resolves the scopes of the access token: the requested scopes the client is allowed, narrowed by the assertion's
    /// own when it names any. A request that names none takes the assertion's.
    /// </summary>
    /// <param name="openIdContext">The context that holds the tenant.</param>
    /// <param name="openIdClient">The authenticated client.</param>
    /// <param name="tokenRequest">The token request.</param>
    /// <param name="payload">The assertion's payload.</param>
    /// <param name="cancellationToken">The token that cancels the work.</param>
    /// <returns>The scopes to grant, which are empty when none were asked for.</returns>
    private async ValueTask<IReadOnlyList<string>> ResolveScopesAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        ITokenRequest tokenRequest,
        JsonElement payload,
        CancellationToken cancellationToken
    )
    {
        var assertionScopes = payload.GetScopes();
        var candidates = new List<string>();
        HashSet<string>? narrowedBy = null;
        if (tokenRequest.Scopes is { Count: > 0 } requestedScopes)
        {
            candidates.AddRange(requestedScopes);
            if (assertionScopes.Count > 0)
            {
                narrowedBy = new HashSet<string>(assertionScopes, StringComparer.Ordinal);
            }
        }
        else
        {
            candidates.AddRange(assertionScopes);
        }

        if (candidates.Count == 0)
        {
            return [];
        }

        var allowedScopes = await ClientScopeService.GetAllowedScopesAsync(
            openIdContext.Tenant.TenantId,
            openIdClient.ClientId,
            cancellationToken
        );
        var allowed = new HashSet<string>(allowedScopes, StringComparer.Ordinal);

        var effectiveScopes = new List<string>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (
                allowed.Contains(candidate)
                && (narrowedBy is null || narrowedBy.Contains(candidate))
            )
            {
                effectiveScopes.Add(candidate);
            }
        }

        return effectiveScopes;
    }
}
