// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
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
    private const string RedirectUri = "https://client.example/callback";
    private const string TeamClaim = "https://example.com/team";
    private const string ClientId = "it-shaping-client";
    private const string ClientSecret = "shaping-client-secret-value";

    #region Scaffolding

    private sealed class TeamShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(ClaimShapingContext context, CancellationToken cancellationToken)
        {
            context.Api.Set(TeamClaim, "blue");
            context.Api.Remove("email");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(ClaimShapingContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The shaper failed on purpose.");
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
                        Stages = [ClaimShapingStages.AccessToken, ClaimShapingStages.IdToken],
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
        CancellationToken cancellationToken
    )
    {
        var sessionCookie = await InteractiveLogin.SignInAsync(client, UserName, Password, cancellationToken);

        var query =
            $"?client_id={Uri.EscapeDataString(ClientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}"
            + "&response_type=code"
            + "&scope=openid%20email"
            + "&state=abc123"
            + "&prompt=none"
            + TestPkce.QueryParameters;
        using var authorizeRequest = new HttpRequestMessage(HttpMethod.Get, "/oauth2/authorize" + query);
        authorizeRequest.Headers.Add("Cookie", $"{InteractiveLogin.SessionCookieName}={sessionCookie}");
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
        var payloadBytes = BinaryTextEncoding.DecodeToArray(payloadSegment, BinaryTextFormat.Base64UrlStrict);
        return JsonElement.Parse(payloadBytes);
    }

    #endregion

    [Fact]
    public async Task AuthorizationCode_ShapedClaim_IsInTheAccessTokenAndTheIdToken()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedLocalAccountAsync(UserName, Password, Email, true, CancellationToken.None);
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await using var derived = factory.WithWebHostBuilder(UseShaper<TeamShaper>("team"));
        var client = CreateClient(derived);

        using var response = await RedeemCodeAsync(client, CancellationToken.None);

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var root = JsonElement.Parse(body);

        var accessToken = DecodeJwtPayload(root.GetProperty("access_token").GetString()!);
        Assert.Equal("blue", accessToken.GetProperty(TeamClaim).GetString());
        Assert.False(accessToken.TryGetProperty("email", out _));

        var idToken = DecodeJwtPayload(root.GetProperty("id_token").GetString()!);
        Assert.Equal("blue", idToken.GetProperty(TeamClaim).GetString());
        Assert.False(idToken.TryGetProperty("email", out _));
    }

    [Fact]
    public async Task ClientCredentials_ShapedClaim_IsInTheAccessToken()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedConfidentialClientAsync(ClientId, ClientSecret, [], CancellationToken.None);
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
        var accessToken = DecodeJwtPayload(JsonElement.Parse(body).GetProperty("access_token").GetString()!);
        Assert.Equal("blue", accessToken.GetProperty(TeamClaim).GetString());
    }

    [Fact]
    public async Task AuthorizationCode_ShaperThatThrows_IsServerError()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedLocalAccountAsync(UserName, Password, Email, true, CancellationToken.None);
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await using var derived = factory.WithWebHostBuilder(UseShaper<ThrowingShaper>("throwing"));
        var client = CreateClient(derived);

        using var response = await RedeemCodeAsync(client, CancellationToken.None);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = JsonElement.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("server_error", body.GetProperty("error").GetString());
    }
}
