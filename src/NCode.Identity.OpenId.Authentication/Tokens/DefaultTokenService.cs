// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Claims;
using NCode.Identity.Cryptography;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.Authorization.Messages;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Authentication.Persistence;
using NCode.Identity.OpenId.Authentication.ResourceServers;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Authentication.Tokens.Commands;
using NCode.Identity.OpenId.Authentication.Tokens.Models;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Settings;
using NCode.Identity.Time;
using NCode.Jose;
using NCode.Jwt.Issuance;
using NCode.Jwt.Profiles;

namespace NCode.Identity.OpenId.Authentication.Tokens;

/// <summary>
/// Provides a default implementation of the <see cref="ITokenService"/> abstraction.
/// </summary>
internal class DefaultTokenService(
    ICryptoService cryptoService,
    IClientJwtCredentialSelector clientJwtCredentialSelector,
    IAccessTokenPolicyService accessTokenPolicyService,
    IJwtIssuer jwtIssuer,
    IPersistedGrantService persistedGrantService,
    IResourceServerCredentialResolver resourceServerCredentialResolver,
    IAuditEventRecorder auditEventRecorder
) : ITokenService
{
    private ICryptoService CryptoService { get; } = cryptoService;
    private IClientJwtCredentialSelector ClientJwtCredentialSelector { get; } =
        clientJwtCredentialSelector;
    private IAccessTokenPolicyService AccessTokenPolicyService { get; } = accessTokenPolicyService;
    private IJwtIssuer JwtIssuer { get; } = jwtIssuer;
    private IPersistedGrantService PersistedGrantService { get; } = persistedGrantService;
    private IResourceServerCredentialResolver ResourceServerCredentialResolver { get; } =
        resourceServerCredentialResolver;
    private IAuditEventRecorder AuditEventRecorder { get; } = auditEventRecorder;

    private readonly record struct PreparedRefreshToken(
        string Value,
        PersistedGrantId GrantId,
        PersistedGrant<RefreshTokenGrant> Grant,
        DateTimeOffset CreatedWhen,
        TimeSpan Lifetime,
        DateTimeOffset LineageExpiresWhen,
        string? SubjectId
    );

    private static IEnumerable<Claim> FilterClaims(
        IReadOnlySettingCollection settings,
        IEnumerable<Claim> claims
    )
    {
        if (
            !settings.TryGetValue(
                OpenIdSettingKeys.ClaimsSupportedIsStrict,
                out var claimsSupportedIsStrict
            ) || !claimsSupportedIsStrict
        )
        {
            return claims;
        }

        if (
            !settings.TryGetValue(OpenIdSettingKeys.ClaimsSupported, out var claimsSupported)
            || claimsSupported.Count == 0
        )
        {
            return claims;
        }

        var supported =
            claimsSupported as IReadOnlySet<string>
            ?? new HashSet<string>(claimsSupported, StringComparer.Ordinal);
        var filtered = claims.Where(claim => supported.Contains(claim.Type));

        return filtered;
    }

    // The issuer takes the subject claims as a collection: one that is already a collection passes through, and a lazy
    // sequence is read into a list once.
    private static IReadOnlyCollection<Claim> AsCollection(IEnumerable<Claim> claims)
    {
        if (claims is IReadOnlyCollection<Claim> collection)
            return collection;

        var list = new List<Claim>();
        foreach (var claim in claims)
        {
            list.Add(claim);
        }

        return list;
    }

    /// <summary>
    /// Reads a claim that the claims pipeline writes as a non-empty string, such as an access token's <c>jti</c> or
    /// <c>client_id</c>, and refuses a token whose claims lack it.
    /// </summary>
    /// <param name="payloadClaims">The payload claims the claims pipeline wrote.</param>
    /// <param name="claimName">The name of the claim to read.</param>
    /// <returns>The value of the claim.</returns>
    /// <exception cref="InvalidOperationException">
    /// The claims hold no such claim, or one whose value is not a non-empty string.
    /// </exception>
    private static string GetRequiredStringClaim(
        IReadOnlyDictionary<string, object> payloadClaims,
        string claimName
    )
    {
        if (
            payloadClaims.TryGetValue(claimName, out var value)
            && value is string text
            && text.Length > 0
        )
        {
            return text;
        }

        throw new InvalidOperationException($"An access token requires a '{claimName}' claim.");
    }

    private static bool IsEssentialAuthTime(IRequestClaims? requestClaims) =>
        requestClaims?.IdToken is { } idTokenClaims
        && idTokenClaims.TryGetValue(JoseClaimNames.Payload.AuthTime, out var requestClaim)
        && requestClaim?.Essential == true;

    // Guarantees the 'auth_time' claim is present in the ID token for the cases where OpenID Connect makes it mandatory
    // (a max_age request or an essential auth_time claim request), synthesizing it from the authentication properties
    // when the subject principal did not already carry one.
    private static IEnumerable<Claim> EnsureAuthTime(
        OpenIdContext openIdContext,
        SubjectAuthentication ticket,
        CreateSecurityTokenRequest tokenRequest,
        IEnumerable<Claim> claims
    )
    {
        var hasAuthTime = false;

        foreach (var claim in claims)
        {
            hasAuthTime = hasAuthTime || claim.Type == JoseClaimNames.Payload.AuthTime;

            yield return claim;
        }

        // ReSharper disable once InvertIf
        if (!hasAuthTime)
        {
            var subject = ticket.Subject;
            var authenticationProperties = ticket.AuthenticationProperties;

            var issuer = openIdContext.Tenant.Issuer;
            var authTime = authenticationProperties.IssuedUtc ?? tokenRequest.CreatedWhen;

            var identity = openIdContext.Environment.GetSubjectIdentity(subject);

            var authTimeValue = authTime.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var claim = new Claim(
                JoseClaimNames.Payload.AuthTime,
                authTimeValue,
                ClaimValueTypes.Integer64,
                issuer,
                issuer,
                identity
            );

            yield return claim;
        }
    }

    /// <inheritdoc />
    public async ValueTask<SecurityToken> CreateAccessTokenAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        CreateSecurityTokenRequest tokenRequest,
        CancellationToken cancellationToken
    )
    {
        ThrowIfExpiryBoundIsNotLaterThanCreation(tokenRequest);

        var mediator = openIdContext.Mediator;
        var openIdTenant = openIdContext.Tenant;

        // Resolve the resource servers this token targets: they bind its audience (ADR-1026), and their settings bound
        // the token together with the client's (ADR-1158). Disposed after issuance so their transient secret-key
        // providers are released.
        await using var resolution = await ResourceServerCredentialResolver.ResolveAsync(
            openIdContext,
            tokenRequest.EffectiveScopes,
            tokenRequest.Resources ?? [],
            cancellationToken
        );

        // Every access-token setting is read from the combined settings, and the token's credentials are chosen within
        // every bound — or the request is refused (ADR-1158).
        var policy = AccessTokenPolicyService.Evaluate(
            openIdContext,
            openIdClient,
            tokenRequest.Confirmation,
            resolution
        );
        var settings = policy.Settings;
        var signingCredentials = policy.SigningCredentials;
        var encryptionCredentials = policy.EncryptionCredentials;

        var ticket = tokenRequest.SubjectAuthentication;
        var tokenContext = new SecurityTokenContext(
            tokenRequest,
            signingCredentials,
            encryptionCredentials,
            OpenIdConstants.SecurityTokenTypes.AccessToken
        );

        var subjectClaims = new List<Claim>();
        var payloadClaims = CreatePayloadClaims(tokenRequest.ExtraPayloadClaims);

        var accessTokenSubjectClaimsCommand = new GetAccessTokenSubjectClaimsCommand(
            openIdContext,
            openIdClient,
            tokenContext,
            subjectClaims
        );
        await mediator.SendAsync(accessTokenSubjectClaimsCommand, cancellationToken);

        if (
            settings.TryGetValue(
                OpenIdSettingKeys.SendIdClaimsInAccessToken,
                out var sendIdClaimsInAccessToken
            ) && sendIdClaimsInAccessToken
        )
        {
            var idTokenSubjectClaimsCommand = new GetIdTokenSubjectClaimsCommand(
                openIdContext,
                openIdClient,
                tokenContext,
                subjectClaims
            );
            await mediator.SendAsync(idTokenSubjectClaimsCommand, cancellationToken);
        }

        var accessTokenPayloadClaimsCommand = new GetAccessTokenPayloadClaimsCommand(
            openIdContext,
            openIdClient,
            tokenContext,
            subjectClaims,
            payloadClaims
        );
        await mediator.SendAsync(accessTokenPayloadClaimsCommand, cancellationToken);

        var lifetime = settings.GetValue(OpenIdSettingKeys.AccessTokenLifetime);
        var createdWhen = tokenRequest.CreatedWhen;
        var expiresWhen = GetExpiresWhen(createdWhen, lifetime, tokenRequest);
        var tokenLifetime = new TimePeriod { StartTime = createdWhen, EndTime = expiresWhen };

        await PersistUserInfoClaimsGrantAsync(
            openIdContext,
            openIdClient,
            tokenRequest,
            payloadClaims,
            createdWhen,
            expiresWhen - createdWhen,
            cancellationToken
        );

        // auth_time, when known, flows into the access token via the subject-claims handler (RFC 9068 includes it when
        // available); it is not synthesized here.
        var effectiveClaims = FilterClaims(settings, subjectClaims);

        // Bind the access token audience to the resource servers resolved above (ADR-1026); fall back to the client
        // when no resource-server audience applies (for example, a scopeless token).
        IReadOnlyList<string> audience;
        if (resolution.Audiences.Count > 0)
        {
            var audienceValues = new List<string>(resolution.Audiences.Count);
            foreach (var resolvedAudience in resolution.Audiences)
            {
                audienceValues.Add(resolvedAudience);
            }

            audience = audienceValues;
        }
        else
        {
            audience = [openIdClient.ClientId];
        }

        // The builder writes 'sub', 'jti' and 'client_id' itself, so each leaves the claims the pipeline produced and
        // reaches the builder as its own input; every other claim passes through as the pipeline wrote it.
        string? subject = null;
        var issuedSubjectClaims = new List<Claim>(subjectClaims.Count);
        foreach (var claim in effectiveClaims)
        {
            if (claim.Type == JoseClaimNames.Payload.Sub)
            {
                subject ??= claim.Value;
            }
            else
            {
                issuedSubjectClaims.Add(claim);
            }
        }

        if (subject is null)
            throw new InvalidOperationException("An access token requires a subject.");

        var tokenId = GetRequiredStringClaim(payloadClaims, JoseClaimNames.Payload.Jti);
        var clientId = GetRequiredStringClaim(payloadClaims, JoseClaimNames.Payload.ClientId);
        payloadClaims.Remove(JoseClaimNames.Payload.Jti);
        payloadClaims.Remove(JoseClaimNames.Payload.ClientId);

        var builder = new AccessTokenBuilder(
            signingCredentials,
            openIdTenant.Issuer,
            audience,
            subject,
            clientId,
            tokenId,
            createdWhen,
            expiresWhen
        )
        {
            TokenType = settings.GetValue(OpenIdSettingKeys.AccessTokenType),
            EncryptionCredentials = encryptionCredentials,
            SubjectClaims = issuedSubjectClaims,
            ExtraPayloadClaims = payloadClaims,
            ExtraSignatureHeaderClaims = tokenRequest.ExtraSignatureHeaderClaims,
            ExtraEncryptionHeaderClaims = tokenRequest.ExtraEncryptionHeaderClaims,
        };
        var parameters = builder.Build();

        var jwt = await JwtIssuer.IssueAsync(parameters, cancellationToken);
        var securityToken = new SecurityToken
        {
            TokenType = tokenContext.TokenType,
            TokenValue = jwt,
            TokenLifetime = tokenLifetime,
        };
        var subjectId = tokenRequest.SubjectAuthentication?.PrincipalId;

        await AuditEventRecorder.RecordTokenIssuedAsync(
            openIdContext,
            openIdClient,
            subjectId,
            securityToken,
            cancellationToken
        );

        return securityToken;
    }

    private async ValueTask PersistUserInfoClaimsGrantAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        CreateSecurityTokenRequest tokenRequest,
        Dictionary<string, object> payloadClaims,
        DateTimeOffset createdWhen,
        TimeSpan lifetime,
        CancellationToken cancellationToken
    )
    {
        // Persist the UserInfo claims requested via the 'claims' parameter so the UserInfo endpoint can honor them,
        // keyed by the access token's jti and bounded by its lifetime (ADR-1039). Nothing is stored when none were
        // requested, so the common case adds no write.
        var requestClaims = tokenRequest.RequestClaims;
        var userInfoClaims = requestClaims?.UserInfo;
        if (requestClaims is null || userInfoClaims is null || userInfoClaims.Count == 0)
        {
            return;
        }

        if (
            !payloadClaims.TryGetValue(JoseClaimNames.Payload.Jti, out var jtiValue)
            || jtiValue is not string jti
            || string.IsNullOrEmpty(jti)
        )
        {
            return;
        }

        var tenantId = openIdContext.Tenant.TenantId;
        var grantId = PersistedGrantService.CreateGrantId(
            tenantId,
            OpenIdConstants.PersistedGrantTypes.UserInfoClaims,
            jti
        );

        var grant = new PersistedGrant<IRequestClaims>
        {
            TenantId = tenantId,
            ClientId = openIdClient.ClientId,
            SubjectId = tokenRequest.SubjectAuthentication?.PrincipalId,
            SessionId = tokenRequest.SubjectAuthentication?.SessionId,
            Payload = requestClaims,
        };

        await PersistedGrantService.AddAsync(
            openIdContext,
            grantId,
            grant,
            createdWhen,
            lifetime,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async ValueTask<SecurityToken> CreateIdTokenAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        CreateSecurityTokenRequest tokenRequest,
        CancellationToken cancellationToken
    )
    {
        ThrowIfExpiryBoundIsNotLaterThanCreation(tokenRequest);

        var settings = openIdClient.Settings;
        var mediator = openIdContext.Mediator;
        var openIdTenant = openIdContext.Tenant;

        // An ID token is addressed to the client: signed with the tenant's key using the client's registered
        // id_token_signed_response_alg and, when the client registers an encryption algorithm, encrypted to the
        // client's public key (ADR-1155).
        var credentials = await ClientJwtCredentialSelector.SelectCredentialsAsync(
            openIdContext,
            openIdClient,
            ClientJwtProtectionSettings.IdToken,
            cancellationToken
        );

        var signingCredentials =
            credentials.SigningCredentials
            ?? throw new JoseCredentialsNotFoundException(
                "An ID token is always signed, but the client's 'id_token_signed_response_alg' is unset."
            );
        var encryptionCredentials = credentials.EncryptionCredentials;

        var ticket = tokenRequest.SubjectAuthentication;
        var tokenContext = new SecurityTokenContext(
            tokenRequest,
            signingCredentials,
            encryptionCredentials,
            OpenIdConstants.SecurityTokenTypes.IdToken
        );

        var subjectClaims = new List<Claim>();
        var payloadClaims = CreatePayloadClaims(tokenRequest.ExtraPayloadClaims);

        var idTokenSubjectClaimsCommand = new GetIdTokenSubjectClaimsCommand(
            openIdContext,
            openIdClient,
            tokenContext,
            subjectClaims
        );
        await mediator.SendAsync(idTokenSubjectClaimsCommand, cancellationToken);

        var idTokenPayloadClaimsCommand = new GetIdTokenPayloadClaimsCommand(
            openIdContext,
            openIdClient,
            tokenContext,
            subjectClaims,
            payloadClaims
        );
        await mediator.SendAsync(idTokenPayloadClaimsCommand, cancellationToken);

        var lifetime = settings.GetValue(OpenIdSettingKeys.IdTokenLifetime);
        var createdWhen = tokenRequest.CreatedWhen;
        var expiresWhen = GetExpiresWhen(createdWhen, lifetime, tokenRequest);
        var tokenLifetime = new TimePeriod { StartTime = createdWhen, EndTime = expiresWhen };

        var filteredClaims = FilterClaims(settings, subjectClaims);

        // When auth_time is required (a max_age request or an essential auth_time claim request) guarantee it even if
        // the subject principal did not carry one; otherwise it flows (or not) via the subject-claims handler per the
        // always_include_auth_time setting.
        var effectiveClaims =
            ticket.HasValue
            && (tokenRequest.AuthTimeRequired || IsEssentialAuthTime(tokenRequest.RequestClaims))
                ? EnsureAuthTime(openIdContext, ticket.Value, tokenRequest, filteredClaims)
                : filteredClaims;

        var subjectClaimsWithSubject = AsCollection(effectiveClaims);
        var subject =
            subjectClaimsWithSubject
                .FirstOrDefault(claim => claim.Type == JoseClaimNames.Payload.Sub)
                ?.Value
            ?? throw new InvalidOperationException("An ID token has a subject.");
        var issuedSubjectClaims = subjectClaimsWithSubject
            .Where(claim => claim.Type != JoseClaimNames.Payload.Sub)
            .ToList();

        var builder = new IdTokenBuilder(
            signingCredentials,
            openIdTenant.Issuer,
            openIdClient.ClientId,
            subject,
            createdWhen,
            expiresWhen
        )
        {
            EncryptionCredentials = encryptionCredentials,
            Nonce = tokenRequest.Nonce,
            AccessToken = tokenRequest.AccessToken,
            AuthorizationCode = tokenRequest.AuthorizationCode,
            SessionId = tokenRequest.SubjectAuthentication?.SessionId,
            AuthorizedParty = openIdClient.ClientId,
            ExtraPayloadClaims = payloadClaims,
            ExtraSignatureHeaderClaims = tokenRequest.ExtraSignatureHeaderClaims,
        };
        var built = builder.Build();

        // JwtIssuanceParameters is a sealed class of init-only members, so the built parameters are copied member by
        // member, with the subject claims and the encryption header claims that the builder takes no input for; the
        // evaluation-only StatusListReference (NCJEXP0002) stays unset, as the builder leaves it.
        var parameters = new JwtIssuanceParameters
        {
            TokenType = built.TokenType,
            EnsureTokenLifetime = built.EnsureTokenLifetime,
            AddKeyIdHeader = built.AddKeyIdHeader,
            IncludeCertificateChain = built.IncludeCertificateChain,
            SigningCredentials = built.SigningCredentials,
            EncryptionCredentials = built.EncryptionCredentials,

            Issuer = built.Issuer,
            Audiences = built.Audiences,

            IssuedAt = built.IssuedAt,
            NotBefore = built.NotBefore,
            Expires = built.Expires,

            SubjectClaims = issuedSubjectClaims,
            ExtraPayloadClaims = built.ExtraPayloadClaims,

            ExtraSignatureHeaderClaims = built.ExtraSignatureHeaderClaims,
            ExtraEncryptionHeaderClaims = tokenRequest.ExtraEncryptionHeaderClaims,
        };

        var jwt = await JwtIssuer.IssueAsync(parameters, cancellationToken);
        var securityToken = new SecurityToken
        {
            TokenType = tokenContext.TokenType,
            TokenValue = jwt,
            TokenLifetime = tokenLifetime,
        };

        var subjectId = tokenRequest.SubjectAuthentication?.PrincipalId;

        await AuditEventRecorder.RecordTokenIssuedAsync(
            openIdContext,
            openIdClient,
            subjectId,
            securityToken,
            cancellationToken
        );

        return securityToken;
    }

    /// <inheritdoc />
    public async ValueTask<IssuedRefreshToken> CreateRefreshTokenAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        CreateSecurityTokenRequest tokenRequest,
        CancellationToken cancellationToken
    )
    {
        var prepared = PrepareRefreshToken(openIdContext, openIdClient, tokenRequest);

        await PersistedGrantService.AddAsync(
            openIdContext,
            prepared.GrantId,
            prepared.Grant,
            prepared.CreatedWhen,
            prepared.Lifetime,
            cancellationToken
        );

        return await AuditIssuedRefreshTokenAsync(
            openIdContext,
            openIdClient,
            prepared,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async ValueTask<IssuedRefreshToken?> RotateRefreshTokenAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        PersistedGrantId presentedGrantId,
        CreateSecurityTokenRequest tokenRequest,
        CancellationToken cancellationToken
    )
    {
        var prepared = PrepareRefreshToken(openIdContext, openIdClient, tokenRequest);

        var replacementGrantKey = await PersistedGrantService.ReplaceOnceOrDefault(
            openIdContext,
            presentedGrantId,
            prepared.GrantId,
            prepared.Grant,
            prepared.CreatedWhen,
            prepared.Lifetime,
            cancellationToken
        );

        if (replacementGrantKey is null)
            return null;

        return await AuditIssuedRefreshTokenAsync(
            openIdContext,
            openIdClient,
            prepared,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async ValueTask<IssuedRefreshToken?> ReissueRefreshTokenAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        CreateSecurityTokenRequest tokenRequest,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrEmpty(tokenRequest.RefreshTokenLineageId))
            throw new ArgumentException(
                "The request must name the refresh-token rotation family to join.",
                nameof(tokenRequest)
            );

        var prepared = PrepareRefreshToken(openIdContext, openIdClient, tokenRequest);

        var grantKey = await PersistedGrantService.AddToRefreshTokenLineageOrDefault(
            openIdContext,
            prepared.GrantId,
            prepared.Grant,
            prepared.CreatedWhen,
            prepared.Lifetime,
            cancellationToken
        );

        if (grantKey is null)
            return null;

        return await AuditIssuedRefreshTokenAsync(
            openIdContext,
            openIdClient,
            prepared,
            cancellationToken
        );
    }

    /// <summary>
    /// Throws when the request's expiry bound is not later than its creation time.
    /// </summary>
    /// <param name="tokenRequest">The <see cref="CreateSecurityTokenRequest"/> to check.</param>
    /// <exception cref="ArgumentException">The expiry bound is not later than the creation time.</exception>
    private static void ThrowIfExpiryBoundIsNotLaterThanCreation(
        CreateSecurityTokenRequest tokenRequest
    )
    {
        if (tokenRequest.ExpiresNoLaterThan <= tokenRequest.CreatedWhen)
        {
            throw new ArgumentException(
                "The token's expiry bound is not later than its creation.",
                nameof(tokenRequest)
            );
        }
    }

    /// <summary>
    /// Gets the expiry of a token: the creation time plus the lifetime, never later than the request's
    /// <see cref="CreateSecurityTokenRequest.ExpiresNoLaterThan"/>.
    /// </summary>
    /// <param name="createdWhen">The creation time of the token.</param>
    /// <param name="lifetime">The lifetime that the settings give the token.</param>
    /// <param name="tokenRequest">The <see cref="CreateSecurityTokenRequest"/> that may bound the expiry.</param>
    /// <returns>The expiry of the token.</returns>
    private static DateTimeOffset GetExpiresWhen(
        DateTimeOffset createdWhen,
        TimeSpan lifetime,
        CreateSecurityTokenRequest tokenRequest
    )
    {
        var expiresWhen = createdWhen + lifetime;
        var bound = tokenRequest.ExpiresNoLaterThan;
        return bound is { } value && value < expiresWhen ? value : expiresWhen;
    }

    private PreparedRefreshToken PrepareRefreshToken(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        CreateSecurityTokenRequest tokenRequest
    )
    {
        if (tokenRequest.ExpiresNoLaterThan is not null)
        {
            throw new ArgumentException(
                "A refresh token cannot be bounded by an expiry, because its rotation family outlives it.",
                nameof(tokenRequest)
            );
        }

        var settings = openIdClient.Settings;

        var subjectAuthentication = tokenRequest.SubjectAuthentication;

        var tenantId = openIdContext.Tenant.TenantId;
        var clientId = openIdClient.ClientId;
        var subjectId = subjectAuthentication?.PrincipalId;

        var refreshToken = CryptoService.GenerateUrlSafeKey(); // 256 bits of entropy

        // A rotation inherits the prior token's lineage; a fresh issuance starts a new family.
        var refreshTokenLineageId =
            tokenRequest.RefreshTokenLineageId ?? CryptoService.GenerateResourceId();

        var persistedGrantId = PersistedGrantService.CreateGrantId(
            tenantId,
            OpenIdConstants.PersistedGrantTypes.RefreshToken,
            refreshToken
        );

        // A rotation or a retry joins the family it inherits, which expires when it always would; a fresh issuance
        // begins a family now. See ADR-1297.
        var createdWhen = tokenRequest.CreatedWhen;
        var lineageCreatedWhen = tokenRequest.RefreshTokenLineageCreatedWhen ?? createdWhen;
        var lineageExpiresWhen = RefreshTokenExpiration.GetLineageExpiresWhen(
            settings,
            lineageCreatedWhen
        );
        var expiresWhen = RefreshTokenExpiration.GetTokenExpiresWhen(
            settings,
            lineageExpiresWhen,
            createdWhen
        );
        if (expiresWhen <= createdWhen)
            throw new ArgumentException(
                "The refresh-token rotation family has expired.",
                nameof(tokenRequest)
            );

        var refreshTokenGrant = new RefreshTokenGrant(
            clientId,
            tokenRequest.OriginalScopes,
            tokenRequest.EffectiveScopes,
            subjectAuthentication,
            tokenRequest.Confirmation,
            lineageCreatedWhen
        );

        var persistedGrant = new PersistedGrant<RefreshTokenGrant>
        {
            TenantId = tenantId,
            ClientId = clientId,
            SubjectId = subjectId,
            SessionId = subjectAuthentication?.SessionId,
            RefreshTokenLineageId = refreshTokenLineageId,
            Payload = refreshTokenGrant,
        };

        return new PreparedRefreshToken(
            refreshToken,
            persistedGrantId,
            persistedGrant,
            createdWhen,
            expiresWhen - createdWhen,
            lineageExpiresWhen,
            subjectId
        );
    }

    private async ValueTask<IssuedRefreshToken> AuditIssuedRefreshTokenAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        PreparedRefreshToken prepared,
        CancellationToken cancellationToken
    )
    {
        var tokenLifetime = new TimePeriod
        {
            StartTime = prepared.CreatedWhen,
            EndTime = prepared.CreatedWhen + prepared.Lifetime,
        };

        var securityToken = new SecurityToken
        {
            TokenType = OpenIdConstants.SecurityTokenTypes.RefreshToken,
            TokenValue = prepared.Value,
            TokenLifetime = tokenLifetime,
        };

        await AuditEventRecorder.RecordTokenIssuedAsync(
            openIdContext,
            openIdClient,
            prepared.SubjectId,
            securityToken,
            cancellationToken
        );

        return new IssuedRefreshToken
        {
            Token = securityToken,
            LineageExpiresWhen = prepared.LineageExpiresWhen,
        };
    }

    private static Dictionary<string, object> CreatePayloadClaims(
        IReadOnlyDictionary<string, object>? initial
    )
    {
        return initial == null
            ? new Dictionary<string, object>(StringComparer.Ordinal)
            : new Dictionary<string, object>(initial, StringComparer.Ordinal);
    }
}
