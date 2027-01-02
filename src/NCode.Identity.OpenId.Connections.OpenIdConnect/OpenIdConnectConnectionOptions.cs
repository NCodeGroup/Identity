// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using NCode.Identity.OpenId.Persistence;
using NCode.Jose;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect;

/// <summary>
/// The options of an <c>oidc</c> connection: a closed object that names one upstream OpenID provider and the client the
/// tenant holds there.
/// </summary>
// See ADR-1562, ADR-1563 and ADR-1564.
internal sealed class OpenIdConnectConnectionOptions
{
    /// <summary>
    /// The name of the member that holds the issuer of the upstream provider.
    /// </summary>
    internal const string IssuerMember = "issuer";

    /// <summary>
    /// The name of the member that holds the identifier of the client at the provider.
    /// </summary>
    internal const string ClientIdMember = "client_id";

    /// <summary>
    /// The name of the member that holds the client authentication method.
    /// </summary>
    internal const string ClientAuthenticationMethodMember = "client_authentication_method";

    /// <summary>
    /// The name of the member that holds the scopes the connection sends.
    /// </summary>
    internal const string ScopesMember = "scopes";

    /// <summary>
    /// The name of the member that holds the options for presented tokens.
    /// </summary>
    internal const string PresentedTokensMember = "presented_tokens";

    /// <summary>
    /// Gets the client authentication methods a connection may use.
    /// </summary>
    private static ImmutableArray<string> ClientAuthenticationMethods { get; } =
    [
        OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic,
        OpenIdProtocol.ClientAuthenticationMethods.ClientSecretPost,
        OpenIdProtocol.ClientAuthenticationMethods.PrivateKeyJwt,
    ];

    /// <summary>
    /// Gets the members the options may hold; any other member is refused.
    /// </summary>
    private static ImmutableArray<string> KnownMembers { get; } =
    [
        IssuerMember,
        ClientIdMember,
        ClientAuthenticationMethodMember,
        ScopesMember,
        ConnectionClaimMappingMembers.ClaimMapping,
        PresentedTokensMember,
    ];

    /// <summary>
    /// Gets the claims the <c>oidc</c> strategy reads when a mapping lists none, each from the upstream claim of the
    /// same name.
    /// </summary>
    internal static IReadOnlyDictionary<string, ImmutableArray<string>> DefaultClaims { get; } =
        new[]
        {
            JoseClaimNames.Payload.Name,
            JoseClaimNames.Payload.GivenName,
            JoseClaimNames.Payload.FamilyName,
            JoseClaimNames.Payload.MiddleName,
            JoseClaimNames.Payload.Nickname,
            JoseClaimNames.Payload.PreferredUsername,
            JoseClaimNames.Payload.Profile,
            JoseClaimNames.Payload.Picture,
            JoseClaimNames.Payload.Website,
            JoseClaimNames.Payload.Gender,
            JoseClaimNames.Payload.Birthdate,
            JoseClaimNames.Payload.Zoneinfo,
            JoseClaimNames.Payload.Locale,
            JoseClaimNames.Payload.Email,
            JoseClaimNames.Payload.PhoneNumber,
        }.ToImmutableDictionary(
            claim => claim,
            claim => ImmutableArray.Create(claim),
            StringComparer.Ordinal
        );

    /// <summary>
    /// Gets the scopes the connection sends when its options list none.
    /// </summary>
    private static ImmutableArray<string> DefaultScopes { get; } =
    [
        OpenIdProtocol.ScopeTypes.OpenId,
        OpenIdProtocol.ScopeTypes.Profile,
        OpenIdProtocol.ScopeTypes.Email,
    ];

    /// <summary>
    /// Gets the issuer of the upstream provider.
    /// </summary>
    public required string Issuer { get; init; }

    /// <summary>
    /// Gets the identifier of the client the tenant holds at the provider.
    /// </summary>
    public required string ClientId { get; init; }

    /// <summary>
    /// Gets the method the client authenticates with at the provider's token endpoint.
    /// </summary>
    public required string ClientAuthenticationMethod { get; init; }

    /// <summary>
    /// Gets the scopes the connection sends, <c>openid</c> first and once.
    /// </summary>
    public required ImmutableArray<string> Scopes { get; init; }

    /// <summary>
    /// Gets the mapping of the provider's claims.
    /// </summary>
    public required ConnectionClaimMapping ClaimMapping { get; init; }

    /// <summary>
    /// Gets the options for the tokens the provider issued that a client presents to this server.
    /// </summary>
    public PresentedTokenOptions PresentedTokens { get; init; } = PresentedTokenOptions.Empty;

    /// <summary>
    /// Determines whether a value is a scope token.
    /// </summary>
    /// <param name="value">The scope to test.</param>
    /// <returns><see langword="true"/> when the value is not empty and holds only scope-token characters.</returns>
    private static bool IsScopeToken(string value) =>
        value.Length > 0 && value.All(c => c is '!' or (>= '#' and <= '[') or (>= ']' and <= '~'));

    /// <summary>
    /// Reads a member that is a string, or <see langword="null"/> when it is absent or another kind.
    /// </summary>
    /// <param name="options">The options document.</param>
    /// <param name="member">The name of the member to read.</param>
    /// <returns>The string, or <see langword="null"/> when the member is absent or is not a string.</returns>
    internal static string? ReadString(JsonElement options, string member) =>
        options.TryGetProperty(member, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    /// <summary>
    /// Reads and validates the issuer member.
    /// </summary>
    /// <param name="options">The options document.</param>
    /// <param name="error">The reason the issuer is invalid, or <see langword="null"/> when it is valid.</param>
    /// <param name="issuer">The issuer as written, or an empty string when the member is absent or empty.</param>
    /// <returns><see langword="true"/> when the issuer is present and valid.</returns>
    private static bool TryParseIssuer(
        JsonElement options,
        [NotNullWhen(false)] out string? error,
        out string issuer
    )
    {
        issuer = string.Empty;
        var value = ReadString(options, IssuerMember);
        if (string.IsNullOrEmpty(value))
        {
            error =
                $"{IssuerMember}: The options of an oidc connection must have an '{IssuerMember}' string.";
            return false;
        }

        issuer = value;
        if (
            value.Length > OpenIdMaxLengths.Issuer
            || !AbsoluteUri.TryParseHttpsServiceUrl(value, out _)
        )
        {
            error =
                $"{IssuerMember}: The issuer must be an absolute https URL without a query or a fragment, of at most {OpenIdMaxLengths.Issuer} characters.";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Reads and validates the scopes member, with <c>openid</c> first and once.
    /// </summary>
    private static bool TryParseScopes(
        JsonElement options,
        [NotNullWhen(false)] out string? error,
        out ImmutableArray<string> scopes
    )
    {
        scopes = DefaultScopes;
        if (!options.TryGetProperty(ScopesMember, out var element))
        {
            error = null;
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            error =
                $"{ScopesMember}: The '{ScopesMember}' member must be an array of scope tokens.";
            return false;
        }

        var builder = ImmutableArray.CreateBuilder<string>();
        builder.Add(OpenIdProtocol.ScopeTypes.OpenId);
        foreach (var item in element.EnumerateArray())
        {
            var scope = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (scope is null || !IsScopeToken(scope))
            {
                error =
                    $"{ScopesMember}: Each scope must be a string without white space, quotes or backslashes.";
                return false;
            }

            if (!builder.Contains(scope, StringComparer.Ordinal))
            {
                builder.Add(scope);
            }
        }

        scopes = builder.ToImmutable();
        error = null;
        return true;
    }

    /// <summary>
    /// Reads the options of an <c>oidc</c> connection.
    /// </summary>
    /// <param name="options">The options document.</param>
    /// <param name="parsed">The options, when they are valid.</param>
    /// <param name="error">A description that starts with the member it names and <c>": "</c>, when they are
    /// not.</param>
    /// <returns><see langword="true"/> when the options are valid.</returns>
    internal static bool TryParse(
        JsonElement options,
        [NotNullWhen(true)] out OpenIdConnectConnectionOptions? parsed,
        [NotNullWhen(false)] out string? error
    )
    {
        parsed = null;
        if (options.ValueKind != JsonValueKind.Object)
        {
            error = $"{IssuerMember}: The options of an oidc connection must be a JSON object.";
            return false;
        }

        foreach (var property in options.EnumerateObject())
        {
            if (!KnownMembers.Contains(property.Name))
            {
                error =
                    $"{property.Name}: The options of an oidc connection have no '{property.Name}' member.";
                return false;
            }
        }

        if (!TryParseIssuer(options, out error, out var issuer))
        {
            return false;
        }

        var clientId = ReadString(options, ClientIdMember);
        if (string.IsNullOrWhiteSpace(clientId))
        {
            error =
                $"{ClientIdMember}: The options of an oidc connection must have a '{ClientIdMember}' string.";
            return false;
        }

        var method = ReadString(options, ClientAuthenticationMethodMember);
        if (method is null || !ClientAuthenticationMethods.Contains(method))
        {
            var allowed = string.Join(", ", ClientAuthenticationMethods);
            error =
                $"{ClientAuthenticationMethodMember}: The '{ClientAuthenticationMethodMember}' must be one of {allowed}.";
            return false;
        }

        if (!TryParseScopes(options, out error, out var scopes))
        {
            return false;
        }

        var claimMapping = new ConnectionClaimMapping();
        if (
            options.TryGetProperty(
                ConnectionClaimMappingMembers.ClaimMapping,
                out var mappingElement
            )
        )
        {
            try
            {
                claimMapping =
                    mappingElement.Deserialize<ConnectionClaimMapping>()
                    ?? throw new JsonException("The claim mapping is null.");
            }
            catch (JsonException)
            {
                error =
                    $"{ConnectionClaimMappingMembers.ClaimMapping}: The claim mapping is not valid.";
                return false;
            }
        }

        var presentedTokens = PresentedTokenOptions.Empty;
        if (
            options.TryGetProperty(PresentedTokensMember, out var presentedElement)
            && !PresentedTokenOptions.TryParse(presentedElement, out presentedTokens, out error)
        )
        {
            return false;
        }

        parsed = new OpenIdConnectConnectionOptions
        {
            Issuer = issuer,
            ClientId = clientId,
            ClientAuthenticationMethod = method,
            Scopes = scopes,
            ClaimMapping = claimMapping,
            PresentedTokens = presentedTokens,
        };
        error = null;
        return true;
    }
}
