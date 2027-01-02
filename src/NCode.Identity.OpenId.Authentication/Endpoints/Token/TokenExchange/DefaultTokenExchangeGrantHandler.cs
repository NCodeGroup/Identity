// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Messages;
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
using NCode.Identity.Persistence.Stores;
using NCode.Jose;
using NCode.Jose.Json;
using NCode.Jose.Time;
using NCode.Jwt.Claims;

namespace NCode.Identity.OpenId.Authentication.Endpoints.Token.TokenExchange;

/// <summary>
/// Provides the default implementation of <see cref="ITokenGrantHandler"/> for the OAuth 2.0 Token Exchange grant
/// (<see href="https://datatracker.ietf.org/doc/html/rfc8693">RFC 8693</see>). It validates the presented
/// <c>subject_token</c> (and optional <c>actor_token</c>), enforces that the requesting client is entitled to the
/// presented tokens, authorizes delegation via the subject token's <c>may_act</c> claim, resolves the subject to a
/// server-owned principal and to the connection it signed in through, and mints the requested token — emitting an
/// <c>act</c> claim for a delegated exchange. An input token that is invalid, or that a policy refuses, is answered
/// with <c>invalid_request</c>, as RFC 8693 §2.2.2 requires.
/// </summary>
internal class DefaultTokenExchangeGrantHandler(
    TimeProvider timeProvider,
    ITokenService tokenService,
    ISubjectTokenValidator subjectTokenValidator,
    IPrincipalResolver principalResolver,
    IStoreManagerFactory storeManagerFactory,
    IClientScopeService clientScopeService,
    IClientPrincipalResolver clientPrincipalResolver,
    IConnectionResolver connectionResolver
) : ITokenGrantHandler
{
    private TimeProvider TimeProvider { get; } = timeProvider;
    private ITokenService TokenService { get; } = tokenService;
    private ISubjectTokenValidator SubjectTokenValidator { get; } = subjectTokenValidator;
    private IPrincipalResolver PrincipalResolver { get; } = principalResolver;
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;
    private IClientScopeService ClientScopeService { get; } = clientScopeService;
    private IClientPrincipalResolver ClientPrincipalResolver { get; } = clientPrincipalResolver;
    private IConnectionResolver ConnectionResolver { get; } = connectionResolver;

    /// <inheritdoc />
    public IReadOnlySet<string> GrantTypes { get; } =
        new HashSet<string>(StringComparer.Ordinal) { OpenIdProtocol.GrantTypes.TokenExchange };

    /// <inheritdoc />
    public async ValueTask<IOpenIdResponse> HandleAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        ITokenRequest tokenRequest,
        ProofOfPossessionBinding proofOfPossessionBinding,
        CancellationToken cancellationToken
    )
    {
        var errorFactory = openIdContext.ErrorFactory;
        var mediator = openIdContext.Mediator;

        // Token exchange is a powerful grant; restrict it to confidential clients so a leaked public-client identifier
        // cannot mint tokens for arbitrary subjects (RFC 8693 §2.1; aligns with Keycloak's standard token exchange).
        if (!openIdClient.IsConfidential)
        {
            return errorFactory
                .UnauthorizedClient("Token exchange requires a confidential client.")
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        var subjectToken = tokenRequest.SubjectToken;
        if (string.IsNullOrEmpty(subjectToken))
        {
            return errorFactory
                .MissingParameter(OpenIdProtocol.Parameters.SubjectToken)
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        var subjectTokenType = tokenRequest.SubjectTokenType;
        if (string.IsNullOrEmpty(subjectTokenType))
        {
            return errorFactory
                .MissingParameter(OpenIdProtocol.Parameters.SubjectTokenType)
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        var subjectResult = await SubjectTokenValidator.ValidateAsync(
            openIdContext,
            openIdClient,
            subjectToken,
            subjectTokenType,
            tokenRequest.Connection,
            cancellationToken
        );
        if (!subjectResult.IsValid)
        {
            return subjectResult.Error;
        }

        // One read of the clock serves every check and the token's creation, so a clock that passes the subject's
        // expiry mid-request cannot leave the created time after the expiry bound.
        var createdWhen = TimeProvider.GetUtcNowWithPrecisionInSeconds();

        // A token of another issuer was judged through its connection, which is the entitlement: the validator checked
        // its audience, so the client need not be the one it was issued to. See ADR-1565.
        var presentedConnection = subjectResult.Connection;
        var isPresentedToken = presentedConnection is not null;
        if (!isPresentedToken && !IsRequesterEntitled(openIdClient, subjectResult.Payload))
        {
            return errorFactory
                .InvalidRequest("The subject_token was not issued to the requesting client.")
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        // A client acting for itself names no end-user whose authority an exchange could carry.
        // See ADR-1466.
        var actingClient = await ClientPrincipalResolver.GetActingClientOrDefaultAsync(
            openIdContext,
            subjectResult.Principal,
            cancellationToken
        );
        if (actingClient is not null)
        {
            return errorFactory
                .InvalidRequest(
                    "The subject_token represents a client acting for itself, which token exchange does not accept."
                )
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        // Validate the requested output type and refresh-token policy before any expensive work (principal resolution,
        // token minting), so a malformed or disallowed request fails fast.
        var requestedTokenType =
            tokenRequest.RequestedTokenType ?? OpenIdProtocol.TokenTypeIdentifiers.AccessToken;
        if (!IsSupportedRequestedTokenType(requestedTokenType))
        {
            return errorFactory
                .InvalidRequest(
                    $"The requested_token_type '{requestedTokenType}' is not supported by this authorization server."
                )
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        // A token that an upstream provider issued, or that the tenant issued for one, never begins a refresh-token
        // family. An exchange of a token the tenant issued for one issues a token that expires no later than it, while
        // the first exchange of an upstream token is bounded by the issued token's own lifetime alone. See ADR-1565.
        var carriesPresentedClaim =
            !isPresentedToken && IsPresentedTokenIssuedByTenant(subjectResult.Payload);
        DateTimeOffset? expiresNoLaterThan = null;
        if (
            (isPresentedToken || carriesPresentedClaim)
            && string.Equals(
                requestedTokenType,
                OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
                StringComparison.Ordinal
            )
        )
        {
            return errorFactory
                .InvalidRequest(
                    "Issuing a refresh token via token exchange is not allowed for a presented token."
                )
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        if (carriesPresentedClaim)
        {
            var hasExp = subjectResult.Payload.TryGetPropertyNumericDate(
                JoseClaimNames.Payload.Exp,
                out var subjectExpiresWhen
            );
            if (!hasExp || subjectExpiresWhen <= createdWhen)
            {
                return errorFactory
                    .InvalidRequest("The subject_token has no expiry later than the request.")
                    .WithStatusCode(StatusCodes.Status400BadRequest);
            }

            expiresNoLaterThan = subjectExpiresWhen;
        }

        if (
            string.Equals(
                requestedTokenType,
                OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
                StringComparison.Ordinal
            ) && !openIdClient.Settings.GetValue(OpenIdSettingKeys.TokenExchangeAllowRefreshToken)
        )
        {
            return errorFactory
                .InvalidRequest(
                    "Issuing a refresh token via token exchange is not enabled for this client."
                )
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        // A refresh token issued by exchange joins the horizon of the authentication it carries, so exchange cannot
        // renew a family. See ADR-1297.
        DateTimeOffset? lineageCreatedWhen = null;
        if (
            string.Equals(
                requestedTokenType,
                OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
                StringComparison.Ordinal
            )
        )
        {
            var authTime = ReadAuthTime(subjectResult.Payload);
            if (authTime is null)
            {
                return errorFactory
                    .InvalidRequest(
                        "The subject_token carries no auth_time, so a refresh token issued for it could outlive the authentication."
                    )
                    .WithStatusCode(StatusCodes.Status400BadRequest);
            }

            if (
                RefreshTokenExpiration.HasLineageExpired(
                    openIdClient.Settings,
                    authTime.Value,
                    createdWhen
                )
            )
            {
                return errorFactory
                    .InvalidRequest(
                        "The subject_token's authentication is older than the refresh token lifetime."
                    )
                    .WithStatusCode(StatusCodes.Status400BadRequest);
            }

            lineageCreatedWhen = authTime;
        }

        // actor_token present => delegation; otherwise impersonation.
        SubjectAuthentication? actorAuthentication = null;
        IReadOnlyDictionary<string, object>? actClaim = null;
        var actorToken = tokenRequest.ActorToken;
        if (!string.IsNullOrEmpty(actorToken))
        {
            var delegationError = await TryBuildDelegationAsync(
                openIdContext,
                openIdClient,
                tokenRequest,
                actorToken,
                subjectResult.Payload,
                isPresentedToken,
                cancellationToken
            );
            if (delegationError.Error is not null)
            {
                return delegationError.Error;
            }

            actorAuthentication = delegationError.ActorAuthentication;
            actClaim = delegationError.ActClaim;
        }

        var principalId = presentedConnection is null
            ? await ResolvePrincipalIdOrDefaultAsync(
                openIdContext,
                subjectResult.Principal,
                cancellationToken
            )
            : await ResolvePresentedPrincipalIdOrDefaultAsync(
                openIdContext,
                presentedConnection,
                subjectResult.Principal,
                subjectResult.Payload,
                cancellationToken
            );
        if (string.IsNullOrEmpty(principalId))
        {
            return errorFactory
                .InvalidRequest(
                    "The subject_token's subject could not be resolved to a known principal."
                )
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        var connectedSubject = presentedConnection is null
            ? await GetConnectedSubjectOrDefaultAsync(
                openIdContext,
                subjectResult.Principal,
                cancellationToken
            )
            : PresentedSubjects.CreateConnectedSubject(
                openIdContext,
                presentedConnection,
                subjectResult.Principal,
                principalId
            );
        if (connectedSubject is null)
        {
            return errorFactory
                .InvalidRequest("The end-user's connection is unknown or disabled.")
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        var authenticationProperties = new AuthenticationProperties
        {
            IssuedUtc = ReadSubjectAuthTime(subjectResult.Payload, isPresentedToken, createdWhen),
        };

        // The subject belongs to this tenant: a subject token this tenant issued names one of its subjects, and a
        // presented token's subject is resolved through one of its connections; an ID token carries no tid claim. See
        // ADR-1225.
        var tenantId = openIdContext.Tenant.TenantId;
        authenticationProperties.SetString(
            OpenIdConstants.AuthenticationPropertyItems.TenantId,
            tenantId
        );

        var subjectAuthentication = SubjectAuthentication.Create(
            openIdContext,
            OpenIdProtocol.GrantTypes.TokenExchange,
            authenticationProperties,
            connectedSubject,
            principalId
        );

        var grant = new TokenExchangeGrant
        {
            SubjectAuthentication = subjectAuthentication,
            ActorAuthentication = actorAuthentication,
            RequestedTokenType = requestedTokenType,
        };

        var validateCommand = new ValidateTokenGrantCommand<TokenExchangeGrant>(
            openIdContext,
            openIdClient,
            tokenRequest,
            grant
        );
        await mediator.SendAsync(validateCommand, cancellationToken);

        var effectiveScopes = await ResolveEffectiveScopesAsync(
            openIdContext,
            openIdClient,
            tokenRequest,
            subjectResult.Payload,
            cancellationToken
        );

        return await CreateTokenResponseAsync(
            openIdContext,
            openIdClient,
            tokenRequest,
            grant,
            effectiveScopes,
            actClaim,
            createdWhen,
            lineageCreatedWhen,
            expiresNoLaterThan,
            isPresentedToken || carriesPresentedClaim,
            proofOfPossessionBinding,
            cancellationToken
        );
    }

    private readonly record struct DelegationResult(
        IOpenIdError? Error,
        SubjectAuthentication? ActorAuthentication,
        IReadOnlyDictionary<string, object>? ActClaim
    );

    private async ValueTask<DelegationResult> TryBuildDelegationAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        ITokenRequest tokenRequest,
        string actorToken,
        JsonElement subjectPayload,
        bool isPresentedToken,
        CancellationToken cancellationToken
    )
    {
        var errorFactory = openIdContext.ErrorFactory;

        var actorTokenType = tokenRequest.ActorTokenType;
        if (string.IsNullOrEmpty(actorTokenType))
        {
            var missingActorTokenTypeError = errorFactory
                .MissingParameter(OpenIdProtocol.Parameters.ActorTokenType)
                .WithStatusCode(StatusCodes.Status400BadRequest);
            return new DelegationResult(missingActorTokenTypeError, null, null);
        }

        var actorResult = await SubjectTokenValidator.ValidateActorAsync(
            openIdContext,
            openIdClient,
            actorToken,
            actorTokenType,
            cancellationToken
        );
        if (!actorResult.IsValid)
        {
            return new DelegationResult(actorResult.Error, null, null);
        }

        if (!IsRequesterEntitled(openIdClient, actorResult.Payload))
        {
            var notIssuedToClientError = errorFactory
                .InvalidRequest("The actor_token was not issued to the requesting client.")
                .WithStatusCode(StatusCodes.Status400BadRequest);
            return new DelegationResult(notIssuedToClientError, null, null);
        }

        var subjectSub = subjectPayload.GetStringOrNull(JoseClaimNames.Payload.Sub);
        var actorSub = actorResult.Payload.GetStringOrNull(JoseClaimNames.Payload.Sub);
        if (string.IsNullOrEmpty(actorSub))
        {
            var noActorSubjectError = errorFactory
                .InvalidRequest("The actor_token does not contain a subject.")
                .WithStatusCode(StatusCodes.Status400BadRequest);
            return new DelegationResult(noActorSubjectError, null, null);
        }

        // The subject and actor must differ; a token that delegates to itself is meaningless and masks a misconfigured
        // actor_token (aligns with Keycloak's delegation validation, RFC 8693 §4.1).
        if (string.Equals(subjectSub, actorSub, StringComparison.Ordinal))
        {
            var sameSubjectError = errorFactory
                .InvalidRequest("The actor_token and subject_token identify the same subject.")
                .WithStatusCode(StatusCodes.Status400BadRequest);
            return new DelegationResult(sameSubjectError, null, null);
        }

        // The subject must have pre-authorized this actor via a may_act claim (RFC 8693 §4.4): the server never lets an
        // arbitrary actor act for a subject without the subject token explicitly naming it.
        var mayActError = ValidateMayAct(
            openIdContext,
            subjectPayload,
            actorResult.Payload,
            actorSub,
            isPresentedToken
        );
        if (mayActError is not null)
        {
            return new DelegationResult(mayActError, null, null);
        }

        var actClaim = BuildActClaim(
            actorResult.Payload,
            actorSub,
            subjectPayload,
            isPresentedToken
        );

        // The actor principal is identified in the act claim; it does not need full principal resolution because the
        // issued token's subject remains the delegating party, not the actor.
        return new DelegationResult(null, null, actClaim);
    }

    private static IOpenIdError? ValidateMayAct(
        OpenIdContext openIdContext,
        JsonElement subjectPayload,
        JsonElement actorPayload,
        string actorSub,
        bool isPresentedToken
    )
    {
        var errorFactory = openIdContext.ErrorFactory;

        if (
            !subjectPayload.TryGetProperty(JoseClaimNames.Payload.MayAct, out var mayAct)
            || mayAct.ValueKind != JsonValueKind.Object
        )
        {
            return errorFactory
                .InvalidRequest("The subject_token does not authorize the presented actor.")
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        var mayActSub = mayAct.GetStringOrNull(JoseClaimNames.Payload.Sub);
        if (!string.Equals(mayActSub, actorSub, StringComparison.Ordinal))
        {
            return errorFactory
                .InvalidRequest("The subject_token does not authorize the presented actor.")
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        // When may_act pins a client_id, the actor_token must have been issued to that client.
        var mayActClientId = mayAct.GetStringOrNull(JoseClaimNames.Payload.ClientId);
        if (!string.IsNullOrEmpty(mayActClientId))
        {
            var actorClientId = actorPayload.GetStringOrNull(JoseClaimNames.Payload.ClientId);
            if (!string.Equals(mayActClientId, actorClientId, StringComparison.Ordinal))
            {
                return errorFactory
                    .InvalidRequest("The subject_token does not authorize the presented actor.")
                    .WithStatusCode(StatusCodes.Status400BadRequest);
            }
        }

        // When may_act pins an issuer, it must match this tenant (self-issued tokens only in this implementation). A
        // presented token's may_act authorizes an actor only when it names the tenant's issuer, since the upstream
        // provider does not speak for this tenant's actors.
        var mayActIssuer = mayAct.GetStringOrNull(JoseClaimNames.Payload.Iss);
        var issuerRequired = isPresentedToken && string.IsNullOrEmpty(mayActIssuer);
        if (
            issuerRequired
            || (
                !string.IsNullOrEmpty(mayActIssuer)
                && !string.Equals(
                    mayActIssuer,
                    openIdContext.Tenant.Issuer,
                    StringComparison.Ordinal
                )
            )
        )
        {
            return errorFactory
                .InvalidRequest("The subject_token does not authorize the presented actor.")
                .WithStatusCode(StatusCodes.Status400BadRequest);
        }

        return null;
    }

    private static Dictionary<string, object> BuildActClaim(
        JsonElement actorPayload,
        string actorSub,
        JsonElement subjectPayload,
        bool isPresentedToken
    )
    {
        var act = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [JoseClaimNames.Payload.Sub] = actorSub,
        };

        var actorClientId = actorPayload.GetStringOrNull(JoseClaimNames.Payload.ClientId);
        if (!string.IsNullOrEmpty(actorClientId))
        {
            act[JoseClaimNames.Payload.ClientId] = actorClientId;
        }

        // Preserve the delegation chain: if the subject token already carries an act claim, nest it inside the new
        // actor's act claim so the full chain of prior actors remains expressible (RFC 8693 §4.1). An upstream
        // provider's act claim is not a chain this tenant vouches for, so a presented token's is not copied.
        if (
            !isPresentedToken
            && subjectPayload.TryGetProperty(JoseClaimNames.Payload.Act, out var existingAct)
            && existingAct.ValueKind == JsonValueKind.Object
        )
        {
            act[JoseClaimNames.Payload.Act] = existingAct.Clone();
        }

        return act;
    }

    private async ValueTask<string?> ResolvePrincipalIdOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal subject,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        return await PrincipalResolver.ResolvePrincipalIdOrDefaultAsync(
            openIdContext,
            subject,
            storeManager,
            cancellationToken
        );
    }

    /// <summary>
    /// Resolves the identifier of the principal that a presented token's subject maps to through its connection.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> whose tenant owns the connection.</param>
    /// <param name="connection">The <see cref="ResolvedConnection"/> that the presented token arrived through.</param>
    /// <param name="principal">The principal of the validated presented token.</param>
    /// <param name="payload">The payload of the presented token, whose issuer the resolution reads.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The identifier of the resolved principal, or <see langword="null"/> when the token carries no subject
    /// or the subject maps to no known principal.</returns>
    private async ValueTask<string?> ResolvePresentedPrincipalIdOrDefaultAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        JsonElement payload,
        CancellationToken cancellationToken
    )
    {
        var subject = openIdContext.GetSubjectId(principal);
        if (string.IsNullOrEmpty(subject))
        {
            return null;
        }

        var issuer = payload.GetStringOrNull(JoseClaimNames.Payload.Iss);
        return await PresentedSubjects.ResolvePrincipalIdAsync(
            PrincipalResolver,
            openIdContext,
            connection,
            principal,
            subject,
            issuer,
            cancellationToken
        );
    }

    /// <summary>
    /// Determines whether the payload carries the <c>urn:ncode:identity:presented</c> claim as <c>true</c>.
    /// </summary>
    /// <param name="payload">The payload of the validated subject token.</param>
    /// <returns><see langword="true"/> when the payload carries the claim as <c>true</c>; otherwise,
    /// <see langword="false"/>.</returns>
    private static bool IsPresentedTokenIssuedByTenant(JsonElement payload) =>
        payload.TryGetProperty(ConnectionClaimTypes.Presented, out var presented)
        && presented.ValueKind == JsonValueKind.True;

    /// <summary>
    /// Reads the authentication time of the subject token: a presented token's <c>auth_time</c>, else its issued-at
    /// time, never later than the request; a tenant token's <c>auth_time</c>, else the request's time.
    /// </summary>
    /// <param name="payload">The payload of the validated subject token.</param>
    /// <param name="isPresentedToken">Whether the subject token is a presented token.</param>
    /// <param name="createdWhen">The time of the request.</param>
    /// <returns>The authentication time of the subject.</returns>
    private static DateTimeOffset ReadSubjectAuthTime(
        JsonElement payload,
        bool isPresentedToken,
        DateTimeOffset createdWhen
    ) =>
        isPresentedToken
            ? PresentedSubjects.ReadAuthTime(payload, createdWhen)
            : ReadAuthTime(payload) ?? createdWhen;

    /// <summary>
    /// Gets the subject of the exchange with the identifier of the connection it signed in through, which the subject
    /// validation and every later refresh judge it by. An issued token names the connection as <c>idp</c>, and carries
    /// the identifier only when its request asked for that claim, so otherwise the identifier is read from the tenant's
    /// connection of that name.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> whose tenant owns the connection.</param>
    /// <param name="subject">The subject of the validated subject token.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The subject that carries its connection's identifier, the given subject when it carries the identifier
    /// already or names no connection, or <see langword="null"/> when the connection it names does not exist or its
    /// strategy is not registered.</returns>
    // See ADR-1225 and ADR-1535.
    private async ValueTask<ClaimsPrincipal?> GetConnectedSubjectOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal subject,
        CancellationToken cancellationToken
    )
    {
        var connectionId = subject.FindFirstValue(ConnectionClaimTypes.Connection);
        var connectionName = subject.FindFirstValue(JoseClaimNames.Payload.Idp);
        if (!string.IsNullOrEmpty(connectionId) || string.IsNullOrEmpty(connectionName))
        {
            return subject;
        }

        var connection = await ConnectionResolver.GetByNameOrDefaultAsync(
            openIdContext,
            connectionName,
            cancellationToken
        );
        if (connection is null)
        {
            return null;
        }

        // ClaimsPrincipal.Clone shares its identities, so each one is copied and the validated subject stays as it is.
        var identities = subject.Identities.Select(source => source.Clone());
        var connectedSubject = new ClaimsPrincipal(identities);
        var identity = openIdContext.Environment.GetSubjectIdentity(connectedSubject);
        var connectionClaim = new Claim(
            ConnectionClaimTypes.Connection,
            connection.Connection.ConnectionId
        );
        identity.AddClaim(connectionClaim);
        return connectedSubject;
    }

    private async ValueTask<IReadOnlyList<string>> ResolveEffectiveScopesAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        ITokenRequest tokenRequest,
        JsonElement subjectPayload,
        CancellationToken cancellationToken
    )
    {
        // When the client requests scopes they have already been validated against the client's allowed scopes by
        // DefaultValidateTokenRequestHandler, so they are safe to honor as-is.
        if (tokenRequest.Scopes is { Count: > 0 } requestedScopes)
        {
            return requestedScopes;
        }

        // Otherwise default to the subject token's scopes, intersected with what this client is allowed, so an exchange
        // can never widen the requester's authority beyond its own grants (secure downscoping default).
        var subjectScopes = subjectPayload.GetScopes();
        if (subjectScopes.Count == 0)
        {
            return [];
        }

        var allowedScopes = await ClientScopeService.GetAllowedScopesAsync(
            openIdContext.Tenant.TenantId,
            openIdClient.ClientId,
            cancellationToken
        );
        var allowed = new HashSet<string>(allowedScopes, StringComparer.Ordinal);
        return subjectScopes.Where(allowed.Contains).ToList();
    }

    private async ValueTask<IOpenIdResponse> CreateTokenResponseAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        ITokenRequest tokenRequest,
        TokenExchangeGrant grant,
        IReadOnlyList<string> effectiveScopes,
        IReadOnlyDictionary<string, object>? actClaim,
        DateTimeOffset createdWhen,
        DateTimeOffset? lineageCreatedWhen,
        DateTimeOffset? expiresNoLaterThan,
        bool carriesPresentedClaim,
        ProofOfPossessionBinding proofOfPossessionBinding,
        CancellationToken cancellationToken
    )
    {
        var openIdEnvironment = openIdContext.Environment;
        var tokenResponse = TokenResponse.Create(openIdEnvironment);
        tokenResponse.Scopes = effectiveScopes.ToList();

        // RFC 8707 resource indicators and the RFC 8693 audience parameter both narrow the issued token's audience to
        // specific resource servers; combine them into the resource set the credential resolver honors.
        var resources = CombineAudienceAndResources(tokenRequest);

        var extraPayloadClaims = new Dictionary<string, object>(StringComparer.Ordinal);
        if (actClaim is not null)
        {
            extraPayloadClaims[JoseClaimNames.Payload.Act] = actClaim;
        }

        if (carriesPresentedClaim)
        {
            extraPayloadClaims[ConnectionClaimTypes.Presented] = true;
        }

        var securityTokenRequest = new CreateSecurityTokenRequest
        {
            CreatedWhen = createdWhen,
            RefreshTokenLineageCreatedWhen = lineageCreatedWhen,
            ExpiresNoLaterThan = expiresNoLaterThan,
            GrantType = OpenIdProtocol.GrantTypes.TokenExchange,
            OriginalScopes = effectiveScopes,
            EffectiveScopes = effectiveScopes,
            Resources = resources,
            SubjectAuthentication = grant.SubjectAuthentication,
            Confirmation = proofOfPossessionBinding.Confirmation,
            ExtraPayloadClaims = extraPayloadClaims.Count == 0 ? null : extraPayloadClaims,
        };

        if (
            string.Equals(
                grant.RequestedTokenType,
                OpenIdProtocol.TokenTypeIdentifiers.IdToken,
                StringComparison.Ordinal
            )
        )
        {
            var idToken = await TokenService.CreateIdTokenAsync(
                openIdContext,
                openIdClient,
                securityTokenRequest,
                cancellationToken
            );

            // RFC 8693 §2.2.1: the issued token is always returned in the access_token field even when it is not an
            // access token; token_type is not applicable for an id_token.
            tokenResponse.AccessToken = idToken.TokenValue;
            tokenResponse.ExpiresIn = idToken.TokenLifetime.Duration;
            tokenResponse.TokenType = OpenIdProtocol.TokenTypes.NotApplicable;
            tokenResponse.IssuedTokenType = OpenIdProtocol.TokenTypeIdentifiers.IdToken;
            return tokenResponse;
        }

        var accessToken = await TokenService.CreateAccessTokenAsync(
            openIdContext,
            openIdClient,
            securityTokenRequest,
            cancellationToken
        );

        tokenResponse.AccessToken = accessToken.TokenValue;
        tokenResponse.ExpiresIn = accessToken.TokenLifetime.Duration;
        tokenResponse.TokenType = proofOfPossessionBinding.TokenType;
        tokenResponse.IssuedTokenType = OpenIdProtocol.TokenTypeIdentifiers.AccessToken;

        if (
            string.Equals(
                grant.RequestedTokenType,
                OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
                StringComparison.Ordinal
            )
        )
        {
            var refreshTokenRequest = securityTokenRequest with
            {
                AccessToken = tokenResponse.AccessToken,
            };

            var refreshToken = await TokenService.CreateRefreshTokenAsync(
                openIdContext,
                openIdClient,
                refreshTokenRequest,
                cancellationToken
            );

            tokenResponse.SetRefreshToken(refreshToken);
            tokenResponse.IssuedTokenType = OpenIdProtocol.TokenTypeIdentifiers.RefreshToken;
        }

        return tokenResponse;
    }

    private static List<string>? CombineAudienceAndResources(ITokenRequest tokenRequest)
    {
        var combined = new List<string>();

        if (tokenRequest.Resources is { Count: > 0 } resources)
        {
            combined.AddRange(resources);
        }

        if (tokenRequest.Audience is { Count: > 0 } audience)
        {
            combined.AddRange(audience);
        }

        return combined.Count == 0 ? null : combined;
    }

    private static bool IsRequesterEntitled(OpenIdClient openIdClient, JsonElement payload)
    {
        // The requester must be the client the presented token was issued to, or be named in the token's audience, so a
        // client cannot exchange a token that was never intended for it (RFC 8693; aligns with Keycloak).
        var tokenClientId = payload.GetStringOrNull(JoseClaimNames.Payload.ClientId);
        if (string.Equals(tokenClientId, openIdClient.ClientId, StringComparison.Ordinal))
        {
            return true;
        }

        var audiences = payload.GetAudiences();
        return audiences.Contains(openIdClient.ClientId, StringComparer.Ordinal);
    }

    private static bool IsSupportedRequestedTokenType(string requestedTokenType) =>
        string.Equals(
            requestedTokenType,
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            StringComparison.Ordinal
        )
        || string.Equals(
            requestedTokenType,
            OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
            StringComparison.Ordinal
        )
        || string.Equals(
            requestedTokenType,
            OpenIdProtocol.TokenTypeIdentifiers.IdToken,
            StringComparison.Ordinal
        );

    private static DateTimeOffset? ReadAuthTime(JsonElement payload) =>
        payload.TryGetPropertyNumericDate(JoseClaimNames.Payload.AuthTime, out var authTime)
            ? authTime
            : null;
}
