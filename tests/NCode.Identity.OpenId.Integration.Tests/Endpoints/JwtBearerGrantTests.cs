// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.OpenId.Client;
using NCode.Identity.OpenId.Host;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// A confidential client of the downstream tenant presents a JWT that an upstream provider signed as the assertion of
// the JWT bearer grant (RFC 7523), through an oidc connection that lists the assertion use. The provider is a stub
// that serves its discovery document and its key set to the tenant's upstream transport (ADR-1565).
public class JwtBearerGrantTests
{
    private const string DownstreamTenantId = "downstream";
    private const string DownstreamIssuer = "https://downstream.auth.test";
    private const string ProviderIssuer = "https://idp.upstream.test";
    private const string ProviderClientId = "upstream-client";
    private const string ProviderKeyId = "provider-key-1";
    private const string ProviderSubject = "provider-user-1";
    private const string ConnectionName = "partner";
    private const string SecondConnectionName = "partner-two";
    private const string PresentedClaim = "urn:ncode:identity:presented";
    private const string InvalidAssertionDescription = "The assertion is invalid.";
    private const string InvalidGrant = "invalid_grant";

    #region Scaffolding

    private sealed record Scenario
    {
        public bool ClientSupportsTheGrant { get; init; } = true;

        public bool ClientIsPublic { get; init; }

        public bool ConnectionListsTheAssertionUse { get; init; } = true;

        public bool ClientListsTheConnection { get; init; } = true;

        public bool HasSecondConnection { get; init; }
    }

    private sealed record AssertionSpec
    {
        public string Issuer { get; init; } = ProviderIssuer;

        public IReadOnlyList<string> Audiences { get; init; } = [DownstreamIssuer];

        public string? ClientId { get; init; }

        public string? Type { get; init; }

        public bool HasConfirmation { get; init; }

        public TimeSpan Lifetime { get; init; } = TimeSpan.FromMinutes(2);

        public bool HasJwtId { get; init; } = true;

        public string JwtId { get; init; } = Guid.NewGuid().ToString("N");
    }

    private sealed record Arrangement(HttpClient Downstream, string ClientId, string? ClientSecret);

    // The provider's signing key, which signs each assertion and is published as the provider's key set.
    private sealed class ProviderKey : IDisposable
    {
        private RSA Rsa { get; } = RSA.Create(2048);

        public ProviderKey()
        {
            var parameters = Rsa.ExportParameters(false);
            Assert.NotNull(parameters.Modulus);
            Assert.NotNull(parameters.Exponent);
            var key = new Dictionary<string, string>
            {
                ["kty"] = "RSA",
                ["use"] = "sig",
                ["alg"] = "RS256",
                ["kid"] = ProviderKeyId,
                ["n"] = EncodeBase64Url(parameters.Modulus),
                ["e"] = EncodeBase64Url(parameters.Exponent),
            };
            JwksJson = JsonSerializer.Serialize(new { keys = new[] { key } });
        }

        public string JwksJson { get; }

        public string Sign(string signingInput)
        {
            var bytes = SecureEncoding.UTF8.GetBytes(signingInput);
            var signature = Rsa.SignData(
                bytes,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1
            );
            return EncodeBase64Url(signature);
        }

        public void Dispose() => Rsa.Dispose();
    }

    // Stands in for the provider: it answers its discovery document and its key set, and refuses anything else.
    private sealed class StubProviderHandler(string jwksJson) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var address = request.RequestUri?.AbsoluteUri;
            if (
                request.Method == HttpMethod.Get
                && address == ProviderIssuer + "/.well-known/openid-configuration"
            )
            {
                var discovery = JsonSerializer.Serialize(
                    new Dictionary<string, string>
                    {
                        ["issuer"] = ProviderIssuer,
                        ["authorization_endpoint"] = ProviderIssuer + "/authorize",
                        ["token_endpoint"] = ProviderIssuer + "/token",
                        ["jwks_uri"] = ProviderIssuer + "/jwks",
                    }
                );
                return Task.FromResult(CreateJsonResponse(discovery));
            }

            if (request.Method == HttpMethod.Get && address == ProviderIssuer + "/jwks")
            {
                return Task.FromResult(CreateJsonResponse(jwksJson));
            }

            var notFound = new HttpResponseMessage(HttpStatusCode.NotFound);
            return Task.FromResult(notFound);
        }

        private static HttpResponseMessage CreateJsonResponse(string json) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(json, SecureEncoding.UTF8, "application/json"),
            };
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

    // Derives a host of the federated tenants whose upstream transport reaches the stub provider and whose platform
    // enables the JWT bearer grant.
    private static WebApplicationFactory<HostApiMarker> CreateHost(
        FederatedTenantsApplicationFactory factory,
        ProviderKey providerKey
    )
    {
        var jwksJson = providerKey.JwksJson;
        return factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration(configurationBuilder =>
                configurationBuilder.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["OpenId:Platform:Settings:grant_types_supported:4"] = OpenIdProtocol
                            .GrantTypes
                            .JwtBearer,
                    }
                )
            );
            builder.ConfigureTestServices(serviceCollection =>
                serviceCollection
                    .AddHttpClient(OpenIdClientDefaults.UpstreamHttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => new StubProviderHandler(jwksJson))
            );
        });
    }

    private static HttpClient CreateClient(WebApplicationFactory<HostApiMarker> host) =>
        host.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri(DownstreamIssuer),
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

    private static async ValueTask CreateConnectionAsync(
        HttpClient administrator,
        string name,
        Scenario scenario,
        CancellationToken cancellationToken
    )
    {
        var uses = scenario.ConnectionListsTheAssertionUse
            ? new[] { "assertion" }
            : ["subject_token"];
        var options = new Dictionary<string, object>
        {
            ["issuer"] = ProviderIssuer,
            ["client_id"] = ProviderClientId,
            ["client_authentication_method"] = OpenIdProtocol
                .ClientAuthenticationMethods
                .ClientSecretPost,
            ["presented_tokens"] = new Dictionary<string, object> { ["uses"] = uses },
        };
        await PostAsync(
            administrator,
            $"/api/tenants/{DownstreamTenantId}/connections",
            new
            {
                name,
                displayName = name,
                strategy = "oidc",
                isEnabled = true,
                options,
            },
            cancellationToken
        );
    }

    // Creates the downstream tenant, the client that presents assertions and the oidc connections to the provider.
    private static async ValueTask<Arrangement> ArrangeAsync(
        WebApplicationFactory<HostApiMarker> host,
        Scenario scenario,
        CancellationToken cancellationToken
    )
    {
        using var administrator =
            await BootstrapAdminApplicationFactory.TokenRequest.CreateClientAsync(
                host,
                cancellationToken
            );
        await PostAsync(
            administrator,
            $"/api/teams/{HostApplicationFactory.TeamId}/tenants",
            new
            {
                tenantId = DownstreamTenantId,
                displayName = DownstreamTenantId,
                isDisabled = false,
                settings = new Dictionary<string, object>
                {
                    ["grant_types_supported"] = new[]
                    {
                        OpenIdProtocol.GrantTypes.JwtBearer,
                        OpenIdProtocol.GrantTypes.ClientCredentials,
                    },
                },
            },
            cancellationToken
        );

        var grantTypes = scenario.ClientSupportsTheGrant
            ? OpenIdProtocol.GrantTypes.JwtBearer
            : OpenIdProtocol.GrantTypes.ClientCredentials;
        var authenticationMethod = scenario.ClientIsPublic
            ? OpenIdProtocol.ClientAuthenticationMethods.None
            : OpenIdProtocol.ClientAuthenticationMethods.ClientSecretPost;
        var allowedConnections = scenario.ClientListsTheConnection
            ? new[] { ConnectionName, SecondConnectionName }
            : ["local"];
        var client = await PostAsync(
            administrator,
            $"/api/tenants/{DownstreamTenantId}/clients",
            new
            {
                isDisabled = false,
                settings = new Dictionary<string, object>
                {
                    ["grant_types_supported"] = new[] { grantTypes },
                    ["token_endpoint_auth_method"] = authenticationMethod,
                    ["allowed_connections"] = allowedConnections,
                },
            },
            cancellationToken
        );
        var clientId = ReadString(client, "clientId");

        string? clientSecret = null;
        if (!scenario.ClientIsPublic)
        {
            var secret = await PostAsync(
                administrator,
                $"/api/tenants/{DownstreamTenantId}/clients/{clientId}/secrets",
                new
                {
                    secretType = "symmetric",
                    keySizeBits = 256,
                    expiresWhen = DateTimeOffset.UtcNow.AddYears(1),
                },
                cancellationToken
            );
            clientSecret = ReadString(secret, "secretMaterial");
        }

        await CreateConnectionAsync(administrator, ConnectionName, scenario, cancellationToken);
        if (scenario.HasSecondConnection)
        {
            await CreateConnectionAsync(
                administrator,
                SecondConnectionName,
                scenario,
                cancellationToken
            );
        }

        var downstream = CreateClient(host);
        return new Arrangement(downstream, clientId, clientSecret);
    }

    // Builds a compact JWS that the provider's key signs, with the claims and the header the specification names.
    private static string CreateAssertion(ProviderKey providerKey, AssertionSpec spec)
    {
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(1);
        var issuedAt = expiresAt - spec.Lifetime;
        object audience = spec.Audiences.Count == 1 ? spec.Audiences[0] : spec.Audiences;
        var payload = new Dictionary<string, object>
        {
            ["iss"] = spec.Issuer,
            ["sub"] = ProviderSubject,
            ["aud"] = audience,
            ["iat"] = issuedAt.ToUnixTimeSeconds(),
            ["exp"] = expiresAt.ToUnixTimeSeconds(),
        };
        if (spec.HasJwtId)
        {
            payload["jti"] = spec.JwtId;
        }

        if (spec.ClientId is not null)
        {
            payload["client_id"] = spec.ClientId;
        }

        if (spec.HasConfirmation)
        {
            payload["cnf"] = new Dictionary<string, string> { ["jkt"] = "thumbprint" };
        }

        var header = new Dictionary<string, string> { ["alg"] = "RS256", ["kid"] = ProviderKeyId };
        if (spec.Type is not null)
        {
            header["typ"] = spec.Type;
        }

        var headerJson = JsonSerializer.Serialize(header);
        var payloadJson = JsonSerializer.Serialize(payload);
        var headerSegment = EncodeBase64Url(headerJson);
        var payloadSegment = EncodeBase64Url(payloadJson);
        var signingInput = $"{headerSegment}.{payloadSegment}";
        var signature = providerKey.Sign(signingInput);
        return $"{signingInput}.{signature}";
    }

    private static async ValueTask<(HttpStatusCode StatusCode, JsonElement Body)> PostGrantAsync(
        Arrangement arrangement,
        string assertion,
        string? connection,
        CancellationToken cancellationToken
    )
    {
        var parameters = new Dictionary<string, string>
        {
            ["grant_type"] = OpenIdProtocol.GrantTypes.JwtBearer,
            ["client_id"] = arrangement.ClientId,
            ["assertion"] = assertion,
        };
        if (arrangement.ClientSecret is not null)
        {
            parameters["client_secret"] = arrangement.ClientSecret;
        }

        if (connection is not null)
        {
            parameters["connection"] = connection;
        }

        using var content = new FormUrlEncodedContent(parameters);
        using var response = await arrangement.Downstream.PostAsync(
            "/oauth2/token",
            content,
            cancellationToken
        );
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        return (response.StatusCode, JsonElement.Parse(text));
    }

    private static void AssertGranted(HttpStatusCode statusCode, JsonElement body)
    {
        var text = body.GetRawText();
        Assert.True(statusCode == HttpStatusCode.OK, text);
    }

    private static void AssertRefused(HttpStatusCode statusCode, JsonElement body)
    {
        var text = body.GetRawText();
        Assert.True(statusCode == HttpStatusCode.BadRequest, text);
        Assert.Equal(InvalidGrant, body.GetProperty("error").GetString());
        var description = body.GetProperty("error_description").GetString();
        Assert.Equal(InvalidAssertionDescription, description);
    }

    // Runs one grant with the scenario and the assertion, and asserts that the request is refused as invalid_grant.
    private static async ValueTask AssertAssertionIsRefusedAsync(
        Scenario scenario,
        AssertionSpec spec,
        CancellationToken cancellationToken
    )
    {
        using var providerKey = new ProviderKey();
        await using var factory = new FederatedTenantsApplicationFactory();
        await using var host = CreateHost(factory, providerKey);
        var arrangement = await ArrangeAsync(host, scenario, cancellationToken);
        var assertion = CreateAssertion(providerKey, spec);

        var (statusCode, body) = await PostGrantAsync(
            arrangement,
            assertion,
            connection: null,
            cancellationToken
        );

        AssertRefused(statusCode, body);
    }

    #endregion

    #region PostToken Tests

    [Fact]
    public async Task PostToken_WhenAProviderAssertionIsPresented_IssuesAnAccessTokenAloneThatCarriesThePresentedClaim()
    {
        using var providerKey = new ProviderKey();
        await using var factory = new FederatedTenantsApplicationFactory();
        await using var host = CreateHost(factory, providerKey);
        var arrangement = await ArrangeAsync(host, new Scenario(), CancellationToken.None);
        var assertion = CreateAssertion(providerKey, new AssertionSpec());

        var (statusCode, body) = await PostGrantAsync(
            arrangement,
            assertion,
            connection: null,
            CancellationToken.None
        );

        AssertGranted(statusCode, body);
        var issued = ReadString(body, "access_token");
        var payload = ReadPayload(issued);
        Assert.Equal(JsonValueKind.True, payload.GetProperty(PresentedClaim).ValueKind);
        Assert.Equal(DownstreamIssuer, payload.GetProperty("iss").GetString());
        Assert.False(body.TryGetProperty("refresh_token", out _));
        Assert.False(body.TryGetProperty("id_token", out _));
    }

    [Fact]
    public async Task PostToken_WhenTheClientIsPublic_ReturnsInvalidGrant() =>
        await AssertAssertionIsRefusedAsync(
            new Scenario { ClientIsPublic = true },
            new AssertionSpec(),
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheClientDoesNotHoldTheGrant_ReturnsUnauthorizedClient()
    {
        using var providerKey = new ProviderKey();
        await using var factory = new FederatedTenantsApplicationFactory();
        await using var host = CreateHost(factory, providerKey);
        var arrangement = await ArrangeAsync(
            host,
            new Scenario { ClientSupportsTheGrant = false },
            CancellationToken.None
        );
        var assertion = CreateAssertion(providerKey, new AssertionSpec());

        var (statusCode, body) = await PostGrantAsync(
            arrangement,
            assertion,
            connection: null,
            CancellationToken.None
        );

        var text = body.GetRawText();
        Assert.True(statusCode == HttpStatusCode.BadRequest, text);
        Assert.Equal(
            OpenIdProtocol.ErrorCodes.UnauthorizedClient,
            body.GetProperty("error").GetString()
        );
    }

    [Fact]
    public async Task PostToken_WhenTheConnectionListsNoAssertionUse_ReturnsInvalidGrant() =>
        await AssertAssertionIsRefusedAsync(
            new Scenario { ConnectionListsTheAssertionUse = false },
            new AssertionSpec(),
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenNoConnectionNamesTheIssuer_ReturnsInvalidGrant() =>
        await AssertAssertionIsRefusedAsync(
            new Scenario(),
            new AssertionSpec { Issuer = "https://elsewhere.upstream.test" },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheClientDoesNotListTheConnection_ReturnsInvalidGrant() =>
        await AssertAssertionIsRefusedAsync(
            new Scenario { ClientListsTheConnection = false },
            new AssertionSpec(),
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheAssertionNamesASecondAudience_ReturnsInvalidGrant() =>
        await AssertAssertionIsRefusedAsync(
            new Scenario(),
            new AssertionSpec { Audiences = [DownstreamIssuer, "https://another.auth.test"] },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheAssertionNamesAnotherClient_ReturnsInvalidGrant() =>
        await AssertAssertionIsRefusedAsync(
            new Scenario(),
            new AssertionSpec { ClientId = "another-client" },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheAssertionHasAnotherType_ReturnsInvalidGrant() =>
        await AssertAssertionIsRefusedAsync(
            new Scenario(),
            new AssertionSpec { Type = "at+jwt" },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheAssertionIsSenderConstrained_ReturnsInvalidGrant() =>
        await AssertAssertionIsRefusedAsync(
            new Scenario(),
            new AssertionSpec { HasConfirmation = true },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheAssertionLifetimeExceedsTheLimit_ReturnsInvalidGrant() =>
        await AssertAssertionIsRefusedAsync(
            new Scenario(),
            new AssertionSpec { Lifetime = TimeSpan.FromMinutes(11) },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheAssertionHasNoJwtId_ReturnsInvalidGrant() =>
        await AssertAssertionIsRefusedAsync(
            new Scenario(),
            new AssertionSpec { HasJwtId = false },
            CancellationToken.None
        );

    [Fact]
    public async Task PostToken_WhenTheAssertionIsReplayed_ReturnsInvalidGrant()
    {
        using var providerKey = new ProviderKey();
        await using var factory = new FederatedTenantsApplicationFactory();
        await using var host = CreateHost(factory, providerKey);
        var arrangement = await ArrangeAsync(host, new Scenario(), CancellationToken.None);
        var assertion = CreateAssertion(providerKey, new AssertionSpec());
        var (firstStatus, firstBody) = await PostGrantAsync(
            arrangement,
            assertion,
            connection: null,
            CancellationToken.None
        );
        AssertGranted(firstStatus, firstBody);

        var (statusCode, body) = await PostGrantAsync(
            arrangement,
            assertion,
            connection: null,
            CancellationToken.None
        );

        AssertRefused(statusCode, body);
    }

    [Fact]
    public async Task PostToken_WhenTheSameJwtIdComesThroughASecondConnectionOfTheIssuer_ReturnsInvalidGrant()
    {
        using var providerKey = new ProviderKey();
        await using var factory = new FederatedTenantsApplicationFactory();
        await using var host = CreateHost(factory, providerKey);
        var scenario = new Scenario { HasSecondConnection = true };
        var arrangement = await ArrangeAsync(host, scenario, CancellationToken.None);
        var assertion = CreateAssertion(providerKey, new AssertionSpec());
        var (firstStatus, firstBody) = await PostGrantAsync(
            arrangement,
            assertion,
            ConnectionName,
            CancellationToken.None
        );
        AssertGranted(firstStatus, firstBody);

        var (statusCode, body) = await PostGrantAsync(
            arrangement,
            assertion,
            SecondConnectionName,
            CancellationToken.None
        );

        AssertRefused(statusCode, body);
    }

    [Fact]
    public async Task PostToken_WhenARefusedRequestNamesAnotherConnection_LeavesTheAssertionUnspent()
    {
        using var providerKey = new ProviderKey();
        await using var factory = new FederatedTenantsApplicationFactory();
        await using var host = CreateHost(factory, providerKey);
        var arrangement = await ArrangeAsync(host, new Scenario(), CancellationToken.None);
        var assertion = CreateAssertion(providerKey, new AssertionSpec());
        var (refusedStatus, refusedBody) = await PostGrantAsync(
            arrangement,
            assertion,
            "no-such-connection",
            CancellationToken.None
        );
        AssertRefused(refusedStatus, refusedBody);

        var (statusCode, body) = await PostGrantAsync(
            arrangement,
            assertion,
            ConnectionName,
            CancellationToken.None
        );

        AssertGranted(statusCode, body);
    }

    #endregion
}
