// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using NCode.Buffers;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// A client exchanges a token that an upstream tenant of the host issued, through the downstream tenant's oidc
// connection to it: the connection opts in to the use, and its audiences name the clients that may present the token
// (ADR-1565).
public class TokenExchangePresentedTokenTests
{
    private const string UpstreamTenantId = "upstream";
    private const string DownstreamTenantId = "downstream";
    private const string UpstreamIssuer = "https://upstream.auth.test";
    private const string DownstreamOrigin = "https://downstream.auth.test";
    private const string UpstreamTokenUrl = UpstreamIssuer + "/oauth2/token";
    private const string UpstreamRedirectUri = DownstreamOrigin + "/callback";
    private const string UpstreamDefaultAudience = "urn:ncode:openid";
    private const string ConnectionName = "partner";
    private const string SecondConnectionName = "partner-two";
    private const string UserName = "alice";
    private const string Password = "Correct-Horse-9!";
    private const string PresentedClaim = "urn:ncode:identity:presented";
    private const string InvalidTokenDescription =
        "The presented token is invalid, expired, or revoked.";
    private const string RefreshRefusedDescription =
        "Issuing a refresh token via token exchange is not allowed for a presented token.";

    // The access token lifetime and the clock skew of a client are both 5 minutes unless a setting says otherwise.
    private static TimeSpan AccessTokenLifetime { get; } = TimeSpan.FromMinutes(5);
    private static TimeSpan ClockSkew { get; } = TimeSpan.FromMinutes(5);

    #region Scaffolding

    private sealed record Scenario
    {
        public string ConnectionIssuer { get; init; } = UpstreamIssuer;

        public bool ConnectionIsEnabled { get; init; } = true;

        public bool ConnectionListsTheSubjectTokenUse { get; init; } = true;

        public bool AudiencesNameTheUpstreamClient { get; init; } = true;

        public bool AudienceListsTheExchangingClient { get; init; } = true;

        public bool ClientListsTheConnection { get; init; } = true;

        public bool ConnectionRequiresEmailMfa { get; init; }

        public bool HasSecondConnection { get; init; }
    }

    private sealed record Arrangement(
        HttpClient Upstream,
        HttpClient Downstream,
        string UpstreamClientId,
        string UpstreamClientSecret,
        string ExchangingClientId,
        string ExchangingClientSecret
    );

    private sealed record UpstreamTokens(string AccessToken, string IdToken);

    private static HttpClient CreateClient(HostApplicationFactory factory, string origin) =>
        factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri(origin),
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

    private static async ValueTask<JsonElement> PostAsync(
        HttpClient administrator,
        string path,
        object body,
        CancellationToken cancellationToken
    )
    {
        using var response = await administrator.PostAsJsonAsync(path, body, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"POST {path}: {text}");
        return JsonElement.Parse(text);
    }

    private static string ReadString(JsonElement element, string name)
    {
        var value = element.GetProperty(name).GetString();
        Assert.NotNull(value);
        return value;
    }

    private static async ValueTask CreateTenantAsync(
        HttpClient administrator,
        string tenantId,
        CancellationToken cancellationToken
    ) =>
        await PostAsync(
            administrator,
            $"/api/teams/{HostApplicationFactory.TeamId}/tenants",
            new
            {
                tenantId,
                displayName = tenantId,
                isDisabled = false,
                settings = new { },
            },
            cancellationToken
        );

    private static async ValueTask<string> GetLocalConnectionIdAsync(
        HttpClient administrator,
        string tenantId,
        CancellationToken cancellationToken
    )
    {
        var text = await administrator.GetStringAsync(
            $"/api/tenants/{tenantId}/connections",
            cancellationToken
        );
        return JsonElement
            .Parse(text)
            .GetProperty("items")
            .EnumerateArray()
            .Where(item => item.GetProperty("name").GetString() == "local")
            .Select(item => ReadString(item, "connectionId"))
            .Single();
    }

    // Creates a confidential client that authenticates with its secret in the request body, and returns its identifier
    // and its secret.
    private static async ValueTask<(string ClientId, string Secret)> CreateClientAsync(
        HttpClient administrator,
        string tenantId,
        IReadOnlyDictionary<string, object> settings,
        CancellationToken cancellationToken
    )
    {
        var clientSettings = new Dictionary<string, object>(settings)
        {
            ["token_endpoint_auth_method"] = OpenIdProtocol
                .ClientAuthenticationMethods
                .ClientSecretPost,
        };
        var client = await PostAsync(
            administrator,
            $"/api/tenants/{tenantId}/clients",
            new { isDisabled = false, settings = clientSettings },
            cancellationToken
        );
        var clientId = ReadString(client, "clientId");
        var secret = await PostAsync(
            administrator,
            $"/api/tenants/{tenantId}/clients/{clientId}/secrets",
            new
            {
                secretType = "symmetric",
                keySizeBits = 256,
                expiresWhen = DateTimeOffset.UtcNow.AddYears(1),
            },
            cancellationToken
        );
        return (clientId, ReadString(secret, "secretMaterial"));
    }

    private static async ValueTask CreateConnectionAsync(
        HttpClient administrator,
        string name,
        Scenario scenario,
        Arrangement clients,
        CancellationToken cancellationToken
    )
    {
        var uses = scenario.ConnectionListsTheSubjectTokenUse
            ? new[] { "subject_token" }
            : ["assertion"];
        // The upstream writes its default audience into an access token that names no resource server, and the client
        // identifier into an ID token.
        var audienceClients = scenario.AudienceListsTheExchangingClient
            ? new[] { clients.ExchangingClientId }
            : ["another-client"];
        var audiences = new Dictionary<string, string[]>();
        if (scenario.AudiencesNameTheUpstreamClient)
        {
            audiences[UpstreamDefaultAudience] = audienceClients;
            audiences[clients.UpstreamClientId] = audienceClients;
        }
        else
        {
            audiences["api://another-audience"] = audienceClients;
        }
        var presentedTokens = new Dictionary<string, object>
        {
            ["uses"] = uses,
            ["audiences"] = audiences,
        };
        var options = new Dictionary<string, object>
        {
            ["issuer"] = scenario.ConnectionIssuer,
            ["client_id"] = clients.UpstreamClientId,
            ["client_authentication_method"] = OpenIdProtocol
                .ClientAuthenticationMethods
                .ClientSecretPost,
            ["presented_tokens"] = presentedTokens,
        };
        var body = new Dictionary<string, object>
        {
            ["name"] = name,
            ["displayName"] = name,
            ["strategy"] = "oidc",
            ["isEnabled"] = scenario.ConnectionIsEnabled,
            ["options"] = options,
        };
        if (scenario.ConnectionRequiresEmailMfa)
        {
            body["settings"] = new Dictionary<string, object> { ["email_mfa_required"] = true };
        }

        await PostAsync(
            administrator,
            $"/api/tenants/{DownstreamTenantId}/connections",
            body,
            cancellationToken
        );
    }

    // Creates the tenants, the upstream's user and confidential client, and the downstream's client that exchanges
    // tokens and its connections to the upstream.
    private static async ValueTask<Arrangement> ArrangeAsync(
        FederatedTenantsApplicationFactory factory,
        Scenario scenario,
        CancellationToken cancellationToken
    )
    {
        using var administrator = await factory.CreateAdministratorClientAsync(cancellationToken);
        await CreateTenantAsync(administrator, UpstreamTenantId, cancellationToken);
        await CreateTenantAsync(administrator, DownstreamTenantId, cancellationToken);

        var localConnectionId = await GetLocalConnectionIdAsync(
            administrator,
            UpstreamTenantId,
            cancellationToken
        );
        await PostAsync(
            administrator,
            $"/api/tenants/{UpstreamTenantId}/connections/{localConnectionId}/local-accounts",
            new { userName = UserName, password = Password },
            cancellationToken
        );

        var upstreamSettings = new Dictionary<string, object>
        {
            ["redirect_uris"] = new[] { UpstreamRedirectUri },
        };
        var upstreamClient = await CreateClientAsync(
            administrator,
            UpstreamTenantId,
            upstreamSettings,
            cancellationToken
        );

        var allowedConnections = scenario.ClientListsTheConnection
            ? new[] { ConnectionName, SecondConnectionName }
            : ["local"];
        var exchangingSettings = new Dictionary<string, object>
        {
            ["grant_types_supported"] = new[] { OpenIdProtocol.GrantTypes.TokenExchange },
            ["token_exchange_allow_refresh_token"] = true,
            ["allowed_connections"] = allowedConnections,
        };
        var exchangingClient = await CreateClientAsync(
            administrator,
            DownstreamTenantId,
            exchangingSettings,
            cancellationToken
        );

        var upstream = CreateClient(factory, UpstreamIssuer);
        var downstream = CreateClient(factory, DownstreamOrigin);
        var arrangement = new Arrangement(
            upstream,
            downstream,
            upstreamClient.ClientId,
            upstreamClient.Secret,
            exchangingClient.ClientId,
            exchangingClient.Secret
        );

        await CreateConnectionAsync(
            administrator,
            ConnectionName,
            scenario,
            arrangement,
            cancellationToken
        );
        if (scenario.HasSecondConnection)
        {
            await CreateConnectionAsync(
                administrator,
                SecondConnectionName,
                scenario,
                arrangement,
                cancellationToken
            );
        }

        return arrangement;
    }

    private static Uri ReadLocation(HttpResponseMessage response, Uri baseUri)
    {
        Assert.True(
            response.StatusCode is HttpStatusCode.Found or HttpStatusCode.SeeOther,
            $"Expected a redirect, got {response.StatusCode}."
        );
        Assert.NotNull(response.Headers.Location);
        return new Uri(baseUri, response.Headers.Location.OriginalString);
    }

    private static string EncodeBase64Url(ReadOnlySpan<byte> bytes) =>
        BinaryTextEncoding.EncodeToString(bytes, BinaryTextFormat.Base64UrlStrict);

    private static string EncodeBase64Url(string text)
    {
        var bytes = SecureEncoding.UTF8.GetBytes(text);
        return EncodeBase64Url(bytes);
    }

    private static JsonElement ReadPayload(string jwt)
    {
        var payloadSegment = jwt.Split('.')[1];
        var payloadBytes = BinaryTextEncoding.DecodeToArray(
            payloadSegment,
            BinaryTextFormat.Base64UrlStrict
        );
        var payloadText = SecureEncoding.UTF8.GetString(payloadBytes);
        return JsonElement.Parse(payloadText);
    }

    // Builds the DPoP proof (RFC 9449) that binds the upstream's access token to the key.
    private static string CreateDPoPProof(ECDsa key)
    {
        var parameters = key.ExportParameters(false);
        Assert.NotNull(parameters.Q.X);
        Assert.NotNull(parameters.Q.Y);
        var x = EncodeBase64Url(parameters.Q.X);
        var y = EncodeBase64Url(parameters.Q.Y);
        var jwtId = Guid.NewGuid().ToString("N");
        var issuedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header =
            $$$"""{"typ":"dpop+jwt","alg":"ES256","jwk":{"kty":"EC","crv":"P-256","x":"{{{x}}}","y":"{{{y}}}"}}""";
        var payload =
            $$$"""{"jti":"{{{jwtId}}}","htm":"POST","htu":"{{{UpstreamTokenUrl}}}","iat":{{{issuedAt}}}}""";
        var headerSegment = EncodeBase64Url(header);
        var payloadSegment = EncodeBase64Url(payload);
        var signingInput = $"{headerSegment}.{payloadSegment}";
        var signingBytes = SecureEncoding.UTF8.GetBytes(signingInput);
        var signature = key.SignData(
            signingBytes,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation
        );
        var signatureSegment = EncodeBase64Url(signature);
        return $"{signingInput}.{signatureSegment}";
    }

    // Signs the user in at the upstream, runs its authorization code flow for the upstream client and returns the
    // tokens it issues. A key makes the upstream bind the access token to it.
    private static async ValueTask<UpstreamTokens> GetUpstreamTokensAsync(
        Arrangement arrangement,
        ECDsa? dpopKey,
        CancellationToken cancellationToken
    )
    {
        var session = await InteractiveLogin.SignInAsync(
            arrangement.Upstream,
            UserName,
            Password,
            cancellationToken
        );
        var escapedClientId = Uri.EscapeDataString(arrangement.UpstreamClientId);
        var escapedRedirectUri = Uri.EscapeDataString(UpstreamRedirectUri);
        var authorizePath =
            $"/oauth2/authorize?client_id={escapedClientId}&redirect_uri={escapedRedirectUri}"
            + "&response_type=code&scope=openid&state=abc123"
            + TestPkce.QueryParameters;
        using var authorizeRequest = new HttpRequestMessage(HttpMethod.Get, authorizePath);
        authorizeRequest.Headers.Add("Cookie", $"{InteractiveLogin.SessionCookieName}={session}");
        using var authorize = await arrangement.Upstream.SendAsync(
            authorizeRequest,
            cancellationToken
        );
        var redirect = ReadLocation(authorize, new Uri(UpstreamIssuer));
        var code = HttpUtility.ParseQueryString(redirect.Query)["code"];
        Assert.NotNull(code);

        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "/oauth2/token");
        tokenRequest.Content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.AuthorizationCode,
                ["code"] = code,
                ["redirect_uri"] = UpstreamRedirectUri,
                ["client_id"] = arrangement.UpstreamClientId,
                ["client_secret"] = arrangement.UpstreamClientSecret,
                ["code_verifier"] = TestPkce.CodeVerifier,
            }
        );
        if (dpopKey is not null)
        {
            var proof = CreateDPoPProof(dpopKey);
            tokenRequest.Headers.Add("DPoP", proof);
        }

        using var response = await arrangement.Upstream.SendAsync(tokenRequest, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);

        var body = JsonElement.Parse(text);
        var accessToken = ReadString(body, "access_token");
        var idToken = ReadString(body, "id_token");
        return new UpstreamTokens(accessToken, idToken);
    }

    private static async ValueTask<(HttpStatusCode StatusCode, JsonElement Body)> PostExchangeAsync(
        Arrangement arrangement,
        string subjectToken,
        string subjectTokenType,
        IReadOnlyDictionary<string, string> extraParameters,
        CancellationToken cancellationToken
    )
    {
        var parameters = new Dictionary<string, string>(extraParameters)
        {
            ["grant_type"] = OpenIdProtocol.GrantTypes.TokenExchange,
            ["client_id"] = arrangement.ExchangingClientId,
            ["client_secret"] = arrangement.ExchangingClientSecret,
            ["subject_token"] = subjectToken,
            ["subject_token_type"] = subjectTokenType,
        };
        using var content = new FormUrlEncodedContent(parameters);
        using var response = await arrangement.Downstream.PostAsync(
            "/oauth2/token",
            content,
            cancellationToken
        );
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        return (response.StatusCode, JsonElement.Parse(text));
    }

    private static ValueTask<(
        HttpStatusCode StatusCode,
        JsonElement Body
    )> ExchangeAccessTokenAsync(
        Arrangement arrangement,
        string subjectToken,
        CancellationToken cancellationToken
    ) =>
        PostExchangeAsync(
            arrangement,
            subjectToken,
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            new Dictionary<string, string>(),
            cancellationToken
        );

    private static void AssertRefused(
        HttpStatusCode statusCode,
        JsonElement body,
        string description
    )
    {
        Assert.True(statusCode == HttpStatusCode.BadRequest, body.GetRawText());
        Assert.Equal("invalid_request", body.GetProperty("error").GetString());
        Assert.Equal(description, body.GetProperty("error_description").GetString());
    }

    private static async ValueTask AssertTokenIsRefusedAsync(
        Scenario scenario,
        CancellationToken cancellationToken
    )
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        var arrangement = await ArrangeAsync(factory, scenario, cancellationToken);
        var tokens = await GetUpstreamTokensAsync(arrangement, dpopKey: null, cancellationToken);

        var (statusCode, body) = await ExchangeAccessTokenAsync(
            arrangement,
            tokens.AccessToken,
            cancellationToken
        );

        AssertRefused(statusCode, body, InvalidTokenDescription);
    }

    #endregion

    #region PostToken Tests

    [Fact]
    public async Task PostToken_WhenAnUpstreamAccessTokenIsPresented_IssuesATokenThatCarriesThePresentedClaim()
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        var arrangement = await ArrangeAsync(factory, new Scenario(), CancellationToken.None);
        var tokens = await GetUpstreamTokensAsync(
            arrangement,
            dpopKey: null,
            CancellationToken.None
        );

        var (statusCode, body) = await ExchangeAccessTokenAsync(
            arrangement,
            tokens.AccessToken,
            CancellationToken.None
        );

        Assert.True(statusCode == HttpStatusCode.OK, body.GetRawText());
        var issued = ReadString(body, "access_token");
        var payload = ReadPayload(issued);
        Assert.Equal(JsonValueKind.True, payload.GetProperty(PresentedClaim).ValueKind);
        Assert.Equal(DownstreamOrigin, payload.GetProperty("iss").GetString());
    }

    [Fact]
    public async Task PostToken_WhenNoConnectionNamesTheIssuer_ReturnsInvalidRequest() =>
        await AssertTokenIsRefusedAsync(
            new Scenario { ConnectionIssuer = "https://elsewhere.auth.test" },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheConnectionIsDisabled_ReturnsInvalidRequest() =>
        await AssertTokenIsRefusedAsync(
            new Scenario { ConnectionIsEnabled = false },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheClientDoesNotListTheConnection_ReturnsInvalidRequest() =>
        await AssertTokenIsRefusedAsync(
            new Scenario { ClientListsTheConnection = false },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheConnectionListsNoSubjectTokenUse_ReturnsInvalidRequest() =>
        await AssertTokenIsRefusedAsync(
            new Scenario { ConnectionListsTheSubjectTokenUse = false },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheConnectionRequiresEmailMfa_ReturnsInvalidRequest() =>
        await AssertTokenIsRefusedAsync(
            new Scenario { ConnectionRequiresEmailMfa = true },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTwoConnectionsNameTheIssuer_ReturnsInvalidRequest() =>
        await AssertTokenIsRefusedAsync(
            new Scenario { HasSecondConnection = true },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheTokensAudienceEntitlesNoClient_ReturnsInvalidRequest() =>
        await AssertTokenIsRefusedAsync(
            new Scenario { AudiencesNameTheUpstreamClient = false },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheAudienceDoesNotListTheClient_ReturnsInvalidRequest() =>
        await AssertTokenIsRefusedAsync(
            new Scenario { AudienceListsTheExchangingClient = false },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenAnIdTokenIsPresentedAsAnAccessToken_ReturnsInvalidRequest()
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        var arrangement = await ArrangeAsync(factory, new Scenario(), CancellationToken.None);
        var tokens = await GetUpstreamTokensAsync(
            arrangement,
            dpopKey: null,
            CancellationToken.None
        );

        var (statusCode, body) = await ExchangeAccessTokenAsync(
            arrangement,
            tokens.IdToken,
            CancellationToken.None
        );

        AssertRefused(statusCode, body, InvalidTokenDescription);
    }

    [Fact]
    public async Task PostToken_WhenTheTokenIsBoundToAKey_ReturnsInvalidRequest()
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var arrangement = await ArrangeAsync(factory, new Scenario(), CancellationToken.None);
        var tokens = await GetUpstreamTokensAsync(arrangement, key, CancellationToken.None);
        var payload = ReadPayload(tokens.AccessToken);
        Assert.True(payload.TryGetProperty("cnf", out _));

        var (statusCode, body) = await ExchangeAccessTokenAsync(
            arrangement,
            tokens.AccessToken,
            CancellationToken.None
        );

        AssertRefused(statusCode, body, InvalidTokenDescription);
    }

    [Fact]
    public async Task PostToken_WhenTheTokenHasExpiredPastTheClockSkew_ReturnsInvalidRequest()
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        var arrangement = await ArrangeAsync(factory, new Scenario(), CancellationToken.None);
        var tokens = await GetUpstreamTokensAsync(
            arrangement,
            dpopKey: null,
            CancellationToken.None
        );
        var (beforeStatusCode, beforeBody) = await ExchangeAccessTokenAsync(
            arrangement,
            tokens.AccessToken,
            CancellationToken.None
        );
        Assert.True(beforeStatusCode == HttpStatusCode.OK, beforeBody.GetRawText());

        var pastSkew = AccessTokenLifetime + ClockSkew + TimeSpan.FromMinutes(1);
        factory.Clock.Advance(pastSkew);
        var (statusCode, body) = await ExchangeAccessTokenAsync(
            arrangement,
            tokens.AccessToken,
            CancellationToken.None
        );

        AssertRefused(statusCode, body, InvalidTokenDescription);
    }

    [Fact]
    public async Task PostToken_WhenTheSignatureIsChanged_ReturnsInvalidRequest()
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        var arrangement = await ArrangeAsync(factory, new Scenario(), CancellationToken.None);
        var tokens = await GetUpstreamTokensAsync(
            arrangement,
            dpopKey: null,
            CancellationToken.None
        );
        var segments = tokens.AccessToken.Split('.');
        var signature = segments[2];
        var changedFirst = signature[0] == 'A' ? 'B' : 'A';
        var changedSignature = changedFirst + signature[1..];
        var changedToken = $"{segments[0]}.{segments[1]}.{changedSignature}";

        var (statusCode, body) = await ExchangeAccessTokenAsync(
            arrangement,
            changedToken,
            CancellationToken.None
        );

        AssertRefused(statusCode, body, InvalidTokenDescription);
    }

    [Fact]
    public async Task PostToken_WhenTheAlgorithmIsNone_ReturnsInvalidRequest()
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        var arrangement = await ArrangeAsync(factory, new Scenario(), CancellationToken.None);
        var tokens = await GetUpstreamTokensAsync(
            arrangement,
            dpopKey: null,
            CancellationToken.None
        );
        var segments = tokens.AccessToken.Split('.');
        var header = EncodeBase64Url("""{"alg":"none","typ":"at+jwt"}""");
        var unsignedToken = $"{header}.{segments[1]}.";

        var (statusCode, body) = await ExchangeAccessTokenAsync(
            arrangement,
            unsignedToken,
            CancellationToken.None
        );

        AssertRefused(statusCode, body, InvalidTokenDescription);
    }

    [Fact]
    public async Task PostToken_WhenAnUpstreamTokenIsTheActorToken_ReturnsInvalidRequest()
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        var arrangement = await ArrangeAsync(factory, new Scenario(), CancellationToken.None);
        var tokens = await GetUpstreamTokensAsync(
            arrangement,
            dpopKey: null,
            CancellationToken.None
        );
        var actorParameters = new Dictionary<string, string>
        {
            ["actor_token"] = tokens.AccessToken,
            ["actor_token_type"] = OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
        };

        var (statusCode, body) = await PostExchangeAsync(
            arrangement,
            tokens.AccessToken,
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            actorParameters,
            CancellationToken.None
        );

        AssertRefused(statusCode, body, InvalidTokenDescription);
    }

    [Fact]
    public async Task PostToken_WhenARefreshTokenIsRequested_ReturnsInvalidRequest()
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        var arrangement = await ArrangeAsync(factory, new Scenario(), CancellationToken.None);
        var tokens = await GetUpstreamTokensAsync(
            arrangement,
            dpopKey: null,
            CancellationToken.None
        );
        var refreshParameters = new Dictionary<string, string>
        {
            ["requested_token_type"] = OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
        };

        var (statusCode, body) = await PostExchangeAsync(
            arrangement,
            tokens.AccessToken,
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            refreshParameters,
            CancellationToken.None
        );

        AssertRefused(statusCode, body, RefreshRefusedDescription);
    }

    [Fact]
    public async Task PostToken_WhenTheIssuedTokenIsExchanged_KeepsThePresentedClaimAndExpiresNoLater()
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        var arrangement = await ArrangeAsync(factory, new Scenario(), CancellationToken.None);
        var tokens = await GetUpstreamTokensAsync(
            arrangement,
            dpopKey: null,
            CancellationToken.None
        );
        var (firstStatusCode, firstBody) = await ExchangeAccessTokenAsync(
            arrangement,
            tokens.AccessToken,
            CancellationToken.None
        );
        Assert.True(firstStatusCode == HttpStatusCode.OK, firstBody.GetRawText());
        var firstToken = ReadString(firstBody, "access_token");
        var firstPayload = ReadPayload(firstToken);

        var (secondStatusCode, secondBody) = await ExchangeAccessTokenAsync(
            arrangement,
            firstToken,
            CancellationToken.None
        );

        Assert.True(secondStatusCode == HttpStatusCode.OK, secondBody.GetRawText());
        var secondToken = ReadString(secondBody, "access_token");
        var secondPayload = ReadPayload(secondToken);
        Assert.Equal(JsonValueKind.True, secondPayload.GetProperty(PresentedClaim).ValueKind);
        var firstExpiresWhen = firstPayload.GetProperty("exp").GetInt64();
        var secondExpiresWhen = secondPayload.GetProperty("exp").GetInt64();
        Assert.True(secondExpiresWhen <= firstExpiresWhen);
    }

    #endregion
}
