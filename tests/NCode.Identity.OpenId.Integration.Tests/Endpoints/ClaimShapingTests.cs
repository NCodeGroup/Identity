// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.Events;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Host;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// A registered claim shaper changes the claims of the access token and the ID token. See ADR-1570.
public class ClaimShapingTests
{
    private const string UserName = "shaping-user";
    private const string Password = "shaping-password";
    private const string Email = "shaping-user@example.test";
    private const string InfoUserName = "alice";
    private const string InfoPassword = "correct-horse-battery-staple";
    private const string InfoEmail = "alice@localhost";
    private const string RedirectUri = "https://client.example/callback";
    private const string TeamClaim = "https://example.com/team";
    private const string SystemNamespace = "https://example.com/sys/";
    private const string ClientId = "it-shaping-client";
    private const string ClientSecret = "shaping-client-secret-value";

    #region Scaffolding

    private sealed class TeamShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            context.Api.Set(TeamClaim, "blue");
            context.Api.Remove("email");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SystemMetadataShaper : IClaimShaper
    {
        public async ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            var metadata = await context.Event.GetMetadataAsync(cancellationToken);
            if (metadata is { } principalMetadata)
            {
                context.Api.FlattenNamespaced(SystemNamespace, principalMetadata.SystemMetadata);
            }
        }
    }

    private sealed class ThrowingShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        ) => throw new InvalidOperationException("The shaper failed on purpose.");
    }

    private static Action<IWebHostBuilder> UseShaper<TShaper>(string name)
        where TShaper : class, IClaimShaper =>
        builder =>
            builder.ConfigureTestServices(serviceCollection =>
            {
                serviceCollection.AddSingleton<TShaper>();
                serviceCollection.AddSingleton(
                    new ClaimShaperRegistration
                    {
                        Name = name,
                        Stages =
                        [
                            ClaimShapingStages.AccessToken,
                            ClaimShapingStages.IdToken,
                            ClaimShapingStages.UserInfo,
                        ],
                        ShaperType = typeof(TShaper),
                    }
                );
            });

    private static HttpClient CreateClient(WebApplicationFactory<HostApiMarker> factory) =>
        factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

    private static async ValueTask<HttpResponseMessage> RedeemCodeAsync(
        HttpClient client,
        Func<ValueTask>? afterSignIn,
        CancellationToken cancellationToken
    )
    {
        var sessionCookie = await InteractiveLogin.SignInAsync(
            client,
            UserName,
            Password,
            cancellationToken
        );
        if (afterSignIn is not null)
        {
            await afterSignIn();
        }

        var query =
            $"?client_id={Uri.EscapeDataString(ClientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}"
            + "&response_type=code"
            + "&scope=openid%20email"
            + "&state=abc123"
            + "&prompt=none"
            + TestPkce.QueryParameters;
        using var authorizeRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "/oauth2/authorize" + query
        );
        authorizeRequest.Headers.Add(
            "Cookie",
            $"{InteractiveLogin.SessionCookieName}={sessionCookie}"
        );
        using var authorizeResponse = await client.SendAsync(authorizeRequest, cancellationToken);

        var location = authorizeResponse.Headers.Location;
        Assert.NotNull(location);
        var code = System.Web.HttpUtility.ParseQueryString(location.Query)["code"];
        Assert.False(string.IsNullOrEmpty(code), location.OriginalString);

        using var content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = ClientId,
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["code_verifier"] = TestPkce.CodeVerifier,
            }
        );
        return await client.PostAsync("/oauth2/token", content, cancellationToken);
    }

    private static JsonElement DecodeJwtPayload(string jwt)
    {
        var payloadSegment = jwt.Split('.')[1];
        var payloadBytes = BinaryTextEncoding.DecodeToArray(
            payloadSegment,
            BinaryTextFormat.Base64UrlStrict
        );
        return JsonElement.Parse(payloadBytes);
    }

    // Registers a confidential password-grant client through dynamic client registration, issues it an access token for
    // a seeded account and calls the UserInfo endpoint with it.
    private static async ValueTask<(
        string ClientId,
        HttpResponseMessage Response
    )> GetUserInfoAsync(
        HttpClient client,
        IReadOnlyDictionary<string, object> metadata,
        CancellationToken cancellationToken
    )
    {
        var registration = new Dictionary<string, object>(metadata)
        {
            ["grant_types"] = new[] { OpenIdProtocol.GrantTypes.Password },
            ["token_endpoint_auth_method"] = OpenIdProtocol
                .ClientAuthenticationMethods
                .ClientSecretPost,
        };
        using var registerResponse = await client.PostAsJsonAsync(
            "/oauth2/register",
            registration,
            cancellationToken
        );
        var registerBody = await registerResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(registerResponse.StatusCode == HttpStatusCode.Created, registerBody);
        var registered = JsonElement.Parse(registerBody);
        var clientId = registered.GetProperty("client_id").GetString() ?? string.Empty;
        var clientSecret = registered.GetProperty("client_secret").GetString() ?? string.Empty;

        using var tokenContent = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.Password,
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["username"] = InfoUserName,
                ["password"] = InfoPassword,
                ["scope"] = "openid email",
            }
        );
        using var tokenResponse = await client.PostAsync(
            "/oauth2/token",
            tokenContent,
            cancellationToken
        );
        var tokenBody = await tokenResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(tokenResponse.StatusCode == HttpStatusCode.OK, tokenBody);
        var accessToken =
            JsonElement.Parse(tokenBody).GetProperty("access_token").GetString() ?? string.Empty;

        using var request = new HttpRequestMessage(HttpMethod.Get, "/oauth2/userinfo");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var response = await client.SendAsync(request, cancellationToken);
        return (clientId, response);
    }

    #endregion

    #region UserInfo Tests

    [Fact]
    public async Task UserInfo_ShapedClaim_IsInTheJsonResponse()
    {
        await using var factory = new AnonymousRegistrationApplicationFactory();
        await factory.SeedLocalAccountAsync(
            InfoUserName,
            InfoPassword,
            InfoEmail,
            true,
            CancellationToken.None
        );
        await using var derived = factory.WithWebHostBuilder(UseShaper<TeamShaper>("team"));
        var client = CreateClient(derived);
        Dictionary<string, object> metadata = [];

        var (_, response) = await GetUserInfoAsync(client, metadata, CancellationToken.None);
        using var disposable = response;

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var claims = JsonElement.Parse(body);
        Assert.Equal("blue", claims.GetProperty(TeamClaim).GetString());
        Assert.False(claims.TryGetProperty("email", out _));
    }

    [Fact]
    public async Task UserInfo_ShapedClaim_IsInTheSignedJwtResponse()
    {
        await using var factory = new AnonymousRegistrationApplicationFactory();
        await factory.SeedLocalAccountAsync(
            InfoUserName,
            InfoPassword,
            InfoEmail,
            true,
            CancellationToken.None
        );
        await using var derived = factory.WithWebHostBuilder(UseShaper<TeamShaper>("team"));
        var client = CreateClient(derived);
        var metadata = new Dictionary<string, object>
        {
            ["userinfo_signed_response_alg"] = "RS256",
        };

        var (_, response) = await GetUserInfoAsync(client, metadata, CancellationToken.None);
        using var disposable = response;

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.Equal("application/jwt", response.Content.Headers.ContentType?.MediaType);
        var payload = DecodeJwtPayload(body);
        Assert.Equal("blue", payload.GetProperty(TeamClaim).GetString());
        Assert.False(payload.TryGetProperty("email", out _));
    }

    [Fact]
    public async Task UserInfo_AuditedAccess_NamesTheShapedClaim()
    {
        await using var factory = new AnonymousRegistrationApplicationFactory();
        await factory.SeedLocalAccountAsync(
            InfoUserName,
            InfoPassword,
            InfoEmail,
            true,
            CancellationToken.None
        );
        var recorder = new RecordingAuditEventHandler();
        var useShaper = UseShaper<TeamShaper>("team");
        await using var derived = factory.WithWebHostBuilder(builder =>
        {
            useShaper(builder);
            builder.ConfigureAppConfiguration(
                (_, configuration) =>
                    configuration.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["OpenId:Platform:Settings:audit_userinfo_access"] = "true",
                        }
                    )
            );
            builder.ConfigureServices(serviceCollection =>
                serviceCollection.AddSingleton<IEventHandler<IAuditEvent>>(recorder)
            );
        });
        var client = CreateClient(derived);
        Dictionary<string, object> metadata = [];

        var (_, response) = await GetUserInfoAsync(client, metadata, CancellationToken.None);
        using var disposable = response;

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var audited = Assert.Single(recorder.Events.OfType<UserInfoAccessedAuditEvent>());
        Assert.Contains(TeamClaim, audited.ClaimNames);
        Assert.DoesNotContain("email", audited.ClaimNames);
    }

    #endregion

    #region AuthorizationCode Tests

    [Fact]
    public async Task AuthorizationCode_ShapedClaim_IsInTheAccessTokenAndTheIdToken()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            Email,
            true,
            CancellationToken.None
        );
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await using var derived = factory.WithWebHostBuilder(UseShaper<TeamShaper>("team"));
        var client = CreateClient(derived);

        using var response = await RedeemCodeAsync(client, null, CancellationToken.None);

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var root = JsonElement.Parse(body);

        var accessTokenValue = root.GetProperty("access_token").GetString();
        Assert.NotNull(accessTokenValue);
        var accessToken = DecodeJwtPayload(accessTokenValue);
        Assert.Equal("blue", accessToken.GetProperty(TeamClaim).GetString());
        Assert.False(accessToken.TryGetProperty("email", out _));

        var idTokenValue = root.GetProperty("id_token").GetString();
        Assert.NotNull(idTokenValue);
        var idToken = DecodeJwtPayload(idTokenValue);
        Assert.Equal("blue", idToken.GetProperty(TeamClaim).GetString());
        Assert.False(idToken.TryGetProperty("email", out _));
    }

    [Fact]
    public async Task AuthorizationCode_FlattenedSystemMetadata_IsUnderItsNamespace()
    {
        await using var factory = new BootstrapAdminApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            Email,
            true,
            CancellationToken.None
        );
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);

        // The account's principal exists once it has signed in, so its system metadata is set then.
        async ValueTask SetSystemMetadataAsync()
        {
            using var administrator = await factory.CreateAdministratorClientAsync(
                CancellationToken.None
            );
            var accountsPath = await factory.GetLocalAccountsPathAsync(CancellationToken.None);
            using var patchRequest = new HttpRequestMessage(
                HttpMethod.Patch,
                $"{accountsPath}/{localAccountId}/metadata"
            )
            {
                Content = JsonContent.Create(
                    new
                    {
                        systemMetadata = new Dictionary<string, object>
                        {
                            ["plan"] = "gold",
                            ["seats"] = 5,
                        },
                    }
                ),
            };
            using var patchResponse = await administrator.SendAsync(patchRequest);
            var patchBody = await patchResponse.Content.ReadAsStringAsync();
            Assert.True(patchResponse.StatusCode == HttpStatusCode.NoContent, patchBody);
        }

        await using var derived = factory.WithWebHostBuilder(
            UseShaper<SystemMetadataShaper>("system-metadata")
        );
        var client = CreateClient(derived);

        using var response = await RedeemCodeAsync(
            client,
            SetSystemMetadataAsync,
            CancellationToken.None
        );

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var accessTokenValue = JsonElement.Parse(body).GetProperty("access_token").GetString();
        Assert.NotNull(accessTokenValue);
        var accessToken = DecodeJwtPayload(accessTokenValue);
        Assert.Equal("gold", accessToken.GetProperty(SystemNamespace + "plan").GetString());
        Assert.Equal(5, accessToken.GetProperty(SystemNamespace + "seats").GetInt64());
        Assert.False(accessToken.TryGetProperty("plan", out _));
    }

    [Fact]
    public async Task AuthorizationCode_ShaperThatThrows_IsServerError()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            Email,
            true,
            CancellationToken.None
        );
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await using var derived = factory.WithWebHostBuilder(UseShaper<ThrowingShaper>("throwing"));
        var client = CreateClient(derived);

        using var response = await RedeemCodeAsync(client, null, CancellationToken.None);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = JsonElement.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("server_error", body.GetProperty("error").GetString());
    }

    #endregion

    #region ClientCredentials Tests

    [Fact]
    public async Task ClientCredentials_ShapedClaim_IsInTheAccessToken()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedConfidentialClientAsync(
            ClientId,
            ClientSecret,
            [],
            CancellationToken.None
        );
        await factory.SeedResourceServerWithClientGrantAsync(
            ClientId,
            "it-rs-api",
            "https://api.integration.test",
            [TestPlatformSettingsProvider.ApiScope],
            CancellationToken.None
        );
        await using var derived = factory.WithWebHostBuilder(UseShaper<TeamShaper>("team"));
        var client = CreateClient(derived);

        using var content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.ClientCredentials,
                ["client_id"] = ClientId,
                ["client_secret"] = ClientSecret,
                ["scope"] = TestPlatformSettingsProvider.ApiScope,
            }
        );
        using var response = await client.PostAsync("/oauth2/token", content);

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var accessTokenValue = JsonElement.Parse(body).GetProperty("access_token").GetString();
        Assert.NotNull(accessTokenValue);
        var accessToken = DecodeJwtPayload(accessTokenValue);
        Assert.Equal("blue", accessToken.GetProperty(TeamClaim).GetString());
    }

    #endregion
}
