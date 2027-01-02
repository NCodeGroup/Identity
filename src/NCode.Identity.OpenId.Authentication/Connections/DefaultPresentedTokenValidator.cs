// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.Logging;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;
using NCode.Jose;

namespace NCode.Identity.OpenId.Authentication.Connections;

/// <summary>
/// Provides the default implementation of <see cref="IPresentedTokenValidator"/>, which selects one connection of the
/// tenant by the unverified issuer of a token and judges the token by that connection's keys, options and claim
/// mapping.
/// </summary>
// See ADR-1565.
internal class DefaultPresentedTokenValidator(
    IConnectionResolver connectionResolver,
    IUpstreamPrincipalFactory principalFactory,
    IConnectionStrategyCatalog strategyCatalog,
    ILogger<DefaultPresentedTokenValidator> logger
) : IPresentedTokenValidator
{
    /// <summary>
    /// The refusal reason when no strategy can read an issuer from the token.
    /// </summary>
    private const string Unreadable = "unreadable";

    /// <summary>
    /// The refusal reason when no connection of the tenant qualifies for the token's issuer.
    /// </summary>
    private const string UnknownIssuer = "unknown_issuer";

    /// <summary>
    /// The refusal reason when more than one connection qualifies for the token's issuer.
    /// </summary>
    private const string AmbiguousIssuer = "ambiguous_issuer";

    /// <summary>
    /// The refusal reason when the token's <c>typ</c> header is malformed or not accepted.
    /// </summary>
    private const string InvalidType = "invalid_type";

    /// <summary>
    /// The refusal reason when the token lacks a claim its use requires.
    /// </summary>
    private const string MissingClaim = "missing_claim";

    /// <summary>
    /// The refusal reason when the token is bound to a key through a <c>cnf</c> claim.
    /// </summary>
    private const string BoundToken = "bound_token";

    /// <summary>
    /// The refusal reason when a subject token is an assertion for the JWT bearer grant.
    /// </summary>
    private const string AssertionToken = "assertion";

    /// <summary>
    /// The refusal reason when a subject token is the provider's application acting for itself.
    /// </summary>
    private const string ClientToken = "client_token";

    /// <summary>
    /// The refusal reason when the token's audience does not entitle the client.
    /// </summary>
    private const string AudienceMismatch = "audience";

    /// <summary>
    /// The refusal reason when an assertion's <c>client_id</c> names another client.
    /// </summary>
    private const string ClientMismatch = "client_mismatch";

    /// <summary>
    /// The refusal reason when the use is neither a subject token nor an assertion.
    /// </summary>
    private const string UnsupportedUse = "unsupported_use";

    /// <summary>
    /// The authentication type of the principal created for a validated token.
    /// </summary>
    private const string AuthenticationType = "presented";

    private IConnectionResolver ConnectionResolver { get; } = connectionResolver;
    private IUpstreamPrincipalFactory PrincipalFactory { get; } = principalFactory;
    private IConnectionStrategyCatalog StrategyCatalog { get; } = strategyCatalog;
    private ILogger<DefaultPresentedTokenValidator> Logger { get; } = logger;

    /// <inheritdoc />
    public async ValueTask<PresentedTokenValidationResult> ValidateAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string token,
        string tokenTypeIdentifier,
        string use,
        string? connectionName,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(openIdContext);
        ArgumentNullException.ThrowIfNull(openIdClient);
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(tokenTypeIdentifier);
        ArgumentNullException.ThrowIfNull(use);

        var strategies = GetPresentedTokenStrategies();

        var issuer = ReadIssuer(strategies, token);
        if (issuer is null)
            return Refuse(Unreadable, null);

        var allowed = await GetAllowedAsync(
            openIdContext,
            openIdClient,
            strategies,
            cancellationToken
        );
        var candidates = GetCandidates(allowed, issuer, use, connectionName);

        var isSubjectToken = string.Equals(
            use,
            PresentedTokenUses.SubjectToken,
            StringComparison.Ordinal
        );
        if (candidates.Count > 1 && isSubjectToken)
        {
            candidates = NarrowByAudience(openIdContext, openIdClient, token, candidates);
        }

        if (candidates.Count == 0)
            return Refuse(UnknownIssuer, null);

        if (candidates.Count > 1)
            return Refuse(AmbiguousIssuer, null);

        var (connection, strategy, options) = candidates[0];

        var clockSkew = openIdClient.Settings.GetValue(OpenIdSettingKeys.ClockSkew);
        var validation = await strategy.ValidateAsync(
            openIdContext,
            connection,
            token,
            clockSkew,
            cancellationToken
        );
        if (!validation.IsValid)
        {
            var strategyReason = validation.FailureReason;
            var reason = string.IsNullOrEmpty(strategyReason)
                ? PresentedTokenFailureReasons.InvalidToken
                : strategyReason;
            return Refuse(reason, connection);
        }

        string? failure;
        if (isSubjectToken)
        {
            failure = await CheckSubjectTokenAsync(
                openIdContext,
                openIdClient,
                tokenTypeIdentifier,
                options,
                issuer,
                strategies,
                validation,
                cancellationToken
            );
        }
        else if (string.Equals(use, PresentedTokenUses.Assertion, StringComparison.Ordinal))
        {
            failure = CheckAssertion(openIdContext, openIdClient, validation);
        }
        else
        {
            failure = UnsupportedUse;
        }

        if (failure is not null)
            return Refuse(failure, connection);

        var principal = await PrincipalFactory.CreateAsync(
            openIdContext,
            connection,
            validation.Identity,
            AuthenticationType,
            cancellationToken
        );

        return PresentedTokenValidationResult.Success(connection, principal, validation.Payload);
    }

    /// <summary>
    /// Logs the refusal and creates the failed result.
    /// </summary>
    /// <param name="reason">The refusal reason.</param>
    /// <param name="connection">The selected connection, or <see langword="null"/> when none was selected.</param>
    private PresentedTokenValidationResult Refuse(string reason, ResolvedConnection? connection)
    {
        Logger.PresentedTokenRefused(connection?.Name, reason);
        return PresentedTokenValidationResult.Fail(reason, connection);
    }

    /// <summary>
    /// Gets the registered connection strategies that can judge a presented token.
    /// </summary>
    private List<IPresentedTokenStrategy> GetPresentedTokenStrategies()
    {
        var strategies = new List<IPresentedTokenStrategy>();
        foreach (var strategy in StrategyCatalog.Strategies)
        {
            if (strategy is IPresentedTokenStrategy presented)
            {
                strategies.Add(presented);
            }
        }

        return strategies;
    }

    /// <summary>
    /// Reads the unverified issuer of a token through the first strategy that can read one.
    /// </summary>
    /// <returns>The issuer, or <see langword="null"/> when no strategy can read one.</returns>
    private static string? ReadIssuer(List<IPresentedTokenStrategy> strategies, string token)
    {
        foreach (var strategy in strategies)
        {
            if (strategy.TryReadIssuer(token, out var issuer))
                return issuer;
        }

        return null;
    }

    /// <summary>
    /// Gets the connections of the strategies' sign-in methods that the client is allowed to use.
    /// </summary>
    private async ValueTask<List<ResolvedConnection>> GetAllowedAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        List<IPresentedTokenStrategy> strategies,
        CancellationToken cancellationToken
    )
    {
        var signInMethods = GetSignInMethods(strategies);

        var allowed = new List<ResolvedConnection>();
        foreach (var signInMethod in signInMethods)
        {
            var connections = await ConnectionResolver.GetAllowedAsync(
                openIdContext,
                openIdClient.Settings,
                signInMethod,
                cancellationToken
            );
            allowed.AddRange(connections);
        }

        return allowed;
    }

    /// <summary>
    /// Gets the enabled connections of the strategies' sign-in methods, whatever the client may use.
    /// </summary>
    private async ValueTask<List<ResolvedConnection>> GetEnabledAsync(
        OpenIdContext openIdContext,
        List<IPresentedTokenStrategy> strategies,
        CancellationToken cancellationToken
    )
    {
        var signInMethods = GetSignInMethods(strategies);

        var enabled = new List<ResolvedConnection>();
        foreach (var signInMethod in signInMethods)
        {
            var connections = await ConnectionResolver.GetEnabledAsync(
                openIdContext,
                signInMethod,
                cancellationToken
            );
            enabled.AddRange(connections);
        }

        return enabled;
    }

    /// <summary>
    /// Gets the distinct sign-in methods of the strategies.
    /// </summary>
    private static List<string> GetSignInMethods(List<IPresentedTokenStrategy> strategies)
    {
        var signInMethods = new List<string>();
        foreach (var strategy in strategies)
        {
            if (!signInMethods.Contains(strategy.SignInMethod, StringComparer.Ordinal))
            {
                signInMethods.Add(strategy.SignInMethod);
            }
        }

        return signInMethods;
    }

    /// <summary>
    /// Gets the allowed connections that name the issuer, accept the use, require no second factor and match the
    /// requested connection name when one is given.
    /// </summary>
    private static List<(
        ResolvedConnection Connection,
        IPresentedTokenStrategy Strategy,
        PresentedTokenOptions Options
    )> GetCandidates(
        List<ResolvedConnection> allowed,
        string issuer,
        string use,
        string? connectionName
    )
    {
        var candidates =
            new List<(
                ResolvedConnection Connection,
                IPresentedTokenStrategy Strategy,
                PresentedTokenOptions Options
            )>();

        foreach (var connection in allowed)
        {
            if (connection.Strategy is not IPresentedTokenStrategy strategy)
                continue;

            var connectionOptions = connection.Connection.Options;
            if (!strategy.NamesIssuer(connectionOptions, issuer))
                continue;

            var options = strategy.GetPresentedTokenOptions(connectionOptions);
            if (!options.Allows(use))
                continue;

            // Neither grant can carry a second factor, so a connection that requires one accepts no presented token.
            var settings = connection.Settings;
            if (
                settings.GetValue(OpenIdSettingKeys.MfaRequired)
                || settings.GetValue(OpenIdSettingKeys.EmailMfaRequired)
            )
                continue;

            if (
                connectionName is not null
                && !string.Equals(
                    connection.Name,
                    connectionName,
                    StringComparison.OrdinalIgnoreCase
                )
            )
                continue;

            candidates.Add((connection, strategy, options));
        }

        return candidates;
    }

    /// <summary>
    /// Narrows the candidates to those whose options entitle the client to the token's unverified audience.
    /// </summary>
    private static List<(
        ResolvedConnection Connection,
        IPresentedTokenStrategy Strategy,
        PresentedTokenOptions Options
    )> NarrowByAudience(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string token,
        List<(
            ResolvedConnection Connection,
            IPresentedTokenStrategy Strategy,
            PresentedTokenOptions Options
        )> candidates
    )
    {
        var narrowed =
            new List<(
                ResolvedConnection Connection,
                IPresentedTokenStrategy Strategy,
                PresentedTokenOptions Options
            )>();

        // The unverified audience only chooses among connections the operator configured, and the selected connection's
        // keys verify the token before anything relies on it.
        if (
            !PresentedTokenPayloads.TryReadUnverifiedPayload(token, out var payload)
            || !TryReadAudiences(payload, out var audiences)
        )
            return narrowed;

        foreach (var candidate in candidates)
        {
            if (IsEntitled(openIdContext, openIdClient, candidate.Options, audiences))
            {
                narrowed.Add(candidate);
            }
        }

        return narrowed;
    }

    /// <summary>
    /// Determines whether an enabled connection of the issuer lists the assertion use.
    /// </summary>
    private static bool IsAssertionListed(List<ResolvedConnection> enabled, string issuer)
    {
        foreach (var connection in enabled)
        {
            if (connection.Strategy is not IPresentedTokenStrategy strategy)
                continue;

            var connectionOptions = connection.Connection.Options;
            if (!strategy.NamesIssuer(connectionOptions, issuer))
                continue;

            var options = strategy.GetPresentedTokenOptions(connectionOptions);
            if (options.Allows(PresentedTokenUses.Assertion))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Judges a validated token as a subject token of token exchange. It reads the tenant's enabled connections only
    /// for a token that could be an assertion.
    /// </summary>
    /// <returns>The refusal reason, or <see langword="null"/> when the token is acceptable.</returns>
    private async ValueTask<string?> CheckSubjectTokenAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string tokenTypeIdentifier,
        PresentedTokenOptions options,
        string issuer,
        List<IPresentedTokenStrategy> strategies,
        PresentedTokenValidation validation,
        CancellationToken cancellationToken
    )
    {
        var header = validation.Header;
        var payload = validation.Payload;

        if (!TryReadType(header, out var type) || !IsTypeAccepted(tokenTypeIdentifier, type))
            return InvalidType;

        if (
            !HasClaim(payload, JoseClaimNames.Payload.Iss)
            || !HasClaim(payload, JoseClaimNames.Payload.Sub)
            || !HasClaim(payload, JoseClaimNames.Payload.Exp)
            || !HasClaim(payload, JoseClaimNames.Payload.Iat)
            || !TryReadAudiences(payload, out var audiences)
        )
            return MissingClaim;

        if (HasClaim(payload, JoseClaimNames.Payload.Cnf))
            return BoundToken;

        // A token addressed to this tenant alone, typed 'JWT' or untyped, is an assertion that the JWT bearer grant
        // spends once, when a connection of the issuer lists that use.
        var isJwtOrUntyped = type is null || IsType(type, JoseTokenTypes.Jwt);
        if (isJwtOrUntyped && NamesOnlyTenant(openIdContext, audiences))
        {
            var enabled = await GetEnabledAsync(openIdContext, strategies, cancellationToken);
            if (IsAssertionListed(enabled, issuer))
                return AssertionToken;
        }

        // The provider's application acting for itself is not an end user.
        if (TryReadString(payload, JoseClaimNames.Payload.Sub, out var subject))
        {
            var isClientId =
                TryReadString(payload, JoseClaimNames.Payload.ClientId, out var clientId)
                && string.Equals(subject, clientId, StringComparison.Ordinal);
            var isAuthorizedParty =
                TryReadString(payload, JoseClaimNames.Payload.Azp, out var authorizedParty)
                && string.Equals(subject, authorizedParty, StringComparison.Ordinal);
            if (isClientId || isAuthorizedParty)
                return ClientToken;
        }

        return IsEntitled(openIdContext, openIdClient, options, audiences)
            ? null
            : AudienceMismatch;
    }

    /// <summary>
    /// Judges a validated token as an assertion of the JWT bearer grant.
    /// </summary>
    /// <returns>The refusal reason, or <see langword="null"/> when the token is acceptable.</returns>
    private static string? CheckAssertion(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        PresentedTokenValidation validation
    )
    {
        var header = validation.Header;
        var payload = validation.Payload;

        if (
            !TryReadType(header, out var type)
            || (type is not null && !IsType(type, JoseTokenTypes.Jwt))
        )
            return InvalidType;

        if (
            !TryReadAudiences(payload, out var audiences)
            || !NamesOnlyTenant(openIdContext, audiences)
        )
            return AudienceMismatch;

        // The assertion names a client of this server only when it carries client_id.
        if (HasClaim(payload, JoseClaimNames.Payload.ClientId))
        {
            var isSameClient =
                TryReadString(payload, JoseClaimNames.Payload.ClientId, out var clientId)
                && string.Equals(clientId, openIdClient.ClientId, StringComparison.Ordinal);
            if (!isSameClient)
                return ClientMismatch;
        }

        if (HasClaim(payload, JoseClaimNames.Payload.Cnf))
            return BoundToken;

        if (
            !HasClaim(payload, JoseClaimNames.Payload.Exp)
            || !HasClaim(payload, JoseClaimNames.Payload.Iat)
            || !HasClaim(payload, JoseClaimNames.Payload.Jti)
        )
            return MissingClaim;

        return null;
    }

    /// <summary>
    /// Determines whether a confidential client may present a token of these audiences, which holds when one is the
    /// tenant's issuer or one the options list for the client.
    /// </summary>
    private static bool IsEntitled(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        PresentedTokenOptions options,
        List<string> audiences
    )
    {
        if (!openIdClient.IsConfidential)
            return false;

        var tenantIssuer = openIdContext.Tenant.Issuer;
        foreach (var audience in audiences)
        {
            if (string.Equals(audience, tenantIssuer, StringComparison.Ordinal))
                return true;

            if (
                options.Audiences.TryGetValue(audience, out var clients)
                && clients.Contains(openIdClient.ClientId, StringComparer.Ordinal)
            )
                return true;
        }

        return false;
    }

    /// <summary>
    /// Determines whether every audience is the tenant's issuer or one of its published URIs.
    /// </summary>
    private static bool NamesOnlyTenant(OpenIdContext openIdContext, List<string> audiences)
    {
        var tenantIssuer = openIdContext.Tenant.Issuer;
        var publishedUris = TenantRequestUri.GetPublishedUris(openIdContext);

        foreach (var audience in audiences)
        {
            var isIssuer = string.Equals(audience, tenantIssuer, StringComparison.Ordinal);
            if (isIssuer || publishedUris.Contains(audience, StringComparer.Ordinal))
                continue;

            return false;
        }

        return true;
    }

    /// <summary>
    /// Determines whether a token's <c>typ</c> header suits the token type identifier the caller gave.
    /// </summary>
    private static bool IsTypeAccepted(string tokenTypeIdentifier, string? type)
    {
        if (
            string.Equals(
                tokenTypeIdentifier,
                OpenIdProtocol.TokenTypeIdentifiers.IdToken,
                StringComparison.Ordinal
            )
        )
            return type is null || IsType(type, JoseTokenTypes.Jwt);

        if (
            string.Equals(
                tokenTypeIdentifier,
                OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
                StringComparison.Ordinal
            )
        )
            return type is not null && IsType(type, JoseTokenTypes.AccessTokenJwt);

        if (
            string.Equals(
                tokenTypeIdentifier,
                OpenIdProtocol.TokenTypeIdentifiers.Jwt,
                StringComparison.Ordinal
            )
        )
            return type is null
                || IsType(type, JoseTokenTypes.Jwt)
                || IsType(type, JoseTokenTypes.AccessTokenJwt);

        return false;
    }

    /// <summary>
    /// Determines whether two media types are the same, where the optional <c>application/</c> prefix is ignored and
    /// the comparison is without case.
    /// </summary>
    private static bool IsType(string type, string expected) =>
        JoseTokenTypes.AreSame(type, expected);

    /// <summary>
    /// Reads the <c>typ</c> header, where an absent one reads as <see langword="null"/> and a malformed one fails.
    /// </summary>
    private static bool TryReadType(JsonElement header, out string? type)
    {
        type = null;
        if (header.ValueKind != JsonValueKind.Object)
            return false;

        if (!header.TryGetProperty(JoseClaimNames.Header.Typ, out var element))
            return true;

        if (element.ValueKind != JsonValueKind.String)
            return false;

        type = element.GetString();
        return !string.IsNullOrEmpty(type);
    }

    /// <summary>
    /// Determines whether the payload holds a claim of that name whose value is not JSON null.
    /// </summary>
    private static bool HasClaim(JsonElement payload, string name)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            return false;

        return payload.TryGetProperty(name, out var element)
            && element.ValueKind != JsonValueKind.Null;
    }

    /// <summary>
    /// Reads a claim that is a non-empty string.
    /// </summary>
    private static bool TryReadString(JsonElement payload, string name, out string value)
    {
        value = string.Empty;
        if (
            payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty(name, out var element)
        )
            return false;

        if (element.ValueKind != JsonValueKind.String)
            return false;

        var text = element.GetString();
        if (string.IsNullOrEmpty(text))
            return false;

        value = text;
        return true;
    }

    /// <summary>
    /// Reads the <c>aud</c> claim, a non-empty string or a non-empty array of non-empty strings.
    /// </summary>
    private static bool TryReadAudiences(JsonElement payload, out List<string> audiences)
    {
        audiences = [];
        if (
            payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty(JoseClaimNames.Payload.Aud, out var element)
        )
            return false;

        if (element.ValueKind == JsonValueKind.String)
        {
            var single = element.GetString();
            if (string.IsNullOrEmpty(single))
                return false;

            audiences.Add(single);
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array)
            return false;

        foreach (var item in element.EnumerateArray())
        {
            var text = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (string.IsNullOrEmpty(text))
            {
                audiences.Clear();
                return false;
            }

            audiences.Add(text);
        }

        return audiences.Count > 0;
    }
}
