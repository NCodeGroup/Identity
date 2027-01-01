// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.Logging;
using NCode.Buffers;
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
    private const string Unreadable = "unreadable";
    private const string UnknownIssuer = "unknown_issuer";
    private const string AmbiguousIssuer = "ambiguous_issuer";
    private const string InvalidToken = "invalid_token";
    private const string InvalidType = "invalid_type";
    private const string MissingClaim = "missing_claim";
    private const string BoundToken = "bound_token";
    private const string AssertionToken = "assertion";
    private const string ClientToken = "client_token";
    private const string AudienceMismatch = "audience";
    private const string ClientMismatch = "client_mismatch";
    private const string UnsupportedUse = "unsupported_use";

    private const string ApplicationTypePrefix = "application/";
    private const string JwtType = "JWT";
    private const string AccessTokenType = "at+jwt";

    private const string TypeHeader = "typ";
    private const string ClientIdClaim = "client_id";
    private const string AuthorizedPartyClaim = "azp";
    private const string AuthenticationType = "presented";

    // A compact JWS has a header, a payload and a signature.
    private const int JwsSegmentCount = 3;
    private const int PayloadSegment = 1;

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
            var reason = string.IsNullOrEmpty(strategyReason) ? InvalidToken : strategyReason;
            return Refuse(reason, connection);
        }

        string? failure;
        if (isSubjectToken)
        {
            var enabled = await GetEnabledAsync(openIdContext, strategies, cancellationToken);
            var assertionListed = IsAssertionListed(enabled, issuer);
            failure = CheckSubjectToken(
                openIdContext,
                openIdClient,
                tokenTypeIdentifier,
                options,
                assertionListed,
                validation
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

    private PresentedTokenValidationResult Refuse(string reason, ResolvedConnection? connection)
    {
        Logger.PresentedTokenRefused(connection?.Name, reason);
        return PresentedTokenValidationResult.Fail(reason, connection);
    }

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

    private static string? ReadIssuer(List<IPresentedTokenStrategy> strategies, string token)
    {
        foreach (var strategy in strategies)
        {
            if (strategy.TryReadIssuer(token, out var issuer))
                return issuer;
        }

        return null;
    }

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
            !TryReadUnverifiedPayload(token, out var payload)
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

    private static string? CheckSubjectToken(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string tokenTypeIdentifier,
        PresentedTokenOptions options,
        bool assertionListed,
        PresentedTokenValidation validation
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
        var isJwtOrUntyped = type is null || IsType(type, JwtType);
        if (assertionListed && isJwtOrUntyped && NamesOnlyTenant(openIdContext, audiences))
            return AssertionToken;

        // The provider's application acting for itself is not an end user.
        if (TryReadString(payload, JoseClaimNames.Payload.Sub, out var subject))
        {
            var isClientId =
                TryReadString(payload, ClientIdClaim, out var clientId)
                && string.Equals(subject, clientId, StringComparison.Ordinal);
            var isAuthorizedParty =
                TryReadString(payload, AuthorizedPartyClaim, out var authorizedParty)
                && string.Equals(subject, authorizedParty, StringComparison.Ordinal);
            if (isClientId || isAuthorizedParty)
                return ClientToken;
        }

        return IsEntitled(openIdContext, openIdClient, options, audiences)
            ? null
            : AudienceMismatch;
    }

    private static string? CheckAssertion(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        PresentedTokenValidation validation
    )
    {
        var header = validation.Header;
        var payload = validation.Payload;

        if (!TryReadType(header, out var type) || (type is not null && !IsType(type, JwtType)))
            return InvalidType;

        if (
            !TryReadAudiences(payload, out var audiences)
            || !NamesOnlyTenant(openIdContext, audiences)
        )
            return AudienceMismatch;

        // The assertion names a client of this server only when it carries client_id.
        if (HasClaim(payload, ClientIdClaim))
        {
            var isSameClient =
                TryReadString(payload, ClientIdClaim, out var clientId)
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

    private static bool IsTypeAccepted(string tokenTypeIdentifier, string? type)
    {
        if (
            string.Equals(
                tokenTypeIdentifier,
                OpenIdProtocol.TokenTypeIdentifiers.IdToken,
                StringComparison.Ordinal
            )
        )
            return type is null || IsType(type, JwtType);

        if (
            string.Equals(
                tokenTypeIdentifier,
                OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
                StringComparison.Ordinal
            )
        )
            return type is not null && IsType(type, AccessTokenType);

        if (
            string.Equals(
                tokenTypeIdentifier,
                OpenIdProtocol.TokenTypeIdentifiers.Jwt,
                StringComparison.Ordinal
            )
        )
            return type is null || IsType(type, JwtType) || IsType(type, AccessTokenType);

        return false;
    }

    // The optional 'application/' prefix of a media type is ignored, and media types compare without case.
    private static bool IsType(string type, string expected)
    {
        var bare = type.StartsWith(ApplicationTypePrefix, StringComparison.OrdinalIgnoreCase)
            ? type[ApplicationTypePrefix.Length..]
            : type;
        return string.Equals(bare, expected, StringComparison.OrdinalIgnoreCase);
    }

    // Reads the 'typ' header, where an absent one reads as null and a malformed one fails.
    private static bool TryReadType(JsonElement header, out string? type)
    {
        type = null;
        if (header.ValueKind != JsonValueKind.Object)
            return false;

        if (!header.TryGetProperty(TypeHeader, out var element))
            return true;

        if (element.ValueKind != JsonValueKind.String)
            return false;

        type = element.GetString();
        return !string.IsNullOrEmpty(type);
    }

    private static bool HasClaim(JsonElement payload, string name)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            return false;

        return payload.TryGetProperty(name, out var element)
            && element.ValueKind != JsonValueKind.Null;
    }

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

    // An encrypted token has more parts and is refused by every strategy's issuer reader before this runs.
    private static bool TryReadUnverifiedPayload(string token, out JsonElement payload)
    {
        payload = default;

        Span<Range> ranges = stackalloc Range[JwsSegmentCount + 1];
        var span = token.AsSpan();
        var count = span.Split(ranges, '.');
        if (count != JwsSegmentCount)
            return false;

        var segment = span[ranges[PayloadSegment]];
        var maxLength = BinaryTextEncoding.GetMaxDecodedLength(
            segment.Length,
            BinaryTextFormat.Base64UrlStrict
        );
        using var lease = BufferFactory.Rent(maxLength, isSensitive: false, out Span<byte> buffer);
        if (
            !BinaryTextEncoding.TryDecode(
                segment,
                BinaryTextFormat.Base64UrlStrict,
                buffer,
                out var written
            )
        )
            return false;

        var utf8 = buffer[..written];
        try
        {
            payload = JsonElement.Parse(utf8);
        }
        catch (JsonException)
        {
            return false;
        }

        return payload.ValueKind == JsonValueKind.Object;
    }
}
