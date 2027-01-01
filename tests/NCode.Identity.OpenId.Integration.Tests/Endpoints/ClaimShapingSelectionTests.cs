// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// A client's claim_shapers setting selects the registered claim shapers that apply to its tokens, and a selection that
// names no registered shaper is refused. See ADR-1570.
public class ClaimShapingSelectionTests
{
    private const string BlueClientId = "it-shaping-blue-client";
    private const string GreenClientId = "it-shaping-green-client";
    private const string ClientSecret = "shaping-selection-client-secret-value";
    private const string ColorClaim = "https://example.com/color";
    private const string BlueScope = "blue.read";
    private const string GreenScope = "green.read";

    #region Scaffolding

    private sealed class SelectionFactory : BootstrapAdminApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(serviceCollection =>
            {
                Register<BlueShaper>(serviceCollection, "blue");
                Register<GreenShaper>(serviceCollection, "green");
            });
        }

        private static void Register<TShaper>(IServiceCollection serviceCollection, string name)
            where TShaper : class, IClaimShaper
        {
            serviceCollection.AddSingleton<TShaper>();
            serviceCollection.AddSingleton(
                new ClaimShaperRegistration
                {
                    Name = name,
                    Stages = [ClaimShapingStages.AccessToken],
                    ShaperType = typeof(TShaper),
                }
            );
        }
    }

    private sealed class BlueShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            context.Api.Set(ColorClaim, "blue");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class GreenShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            context.Api.Set(ColorClaim, "green");
            return ValueTask.CompletedTask;
        }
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

    private static async ValueTask<string> GetColorAsync(
        HttpClient client,
        string clientId,
        string scope,
        CancellationToken cancellationToken
    )
    {
        using var content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.ClientCredentials,
                ["client_id"] = clientId,
                ["client_secret"] = ClientSecret,
                ["scope"] = scope,
            }
        );
        using var response = await client.PostAsync("/oauth2/token", content, cancellationToken);

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var accessTokenValue = JsonElement.Parse(body).GetProperty("access_token").GetString();
        Assert.NotNull(accessTokenValue);
        var accessToken = DecodeJwtPayload(accessTokenValue);
        var color = accessToken.GetProperty(ColorClaim).GetString();
        Assert.NotNull(color);
        return color;
    }

    #endregion

    #region ClientCredentials Tests

    [Fact]
    public async Task ClientCredentials_TwoClientsOfOneTenant_GetTheirSelectedShapersClaims()
    {
        await using var factory = new SelectionFactory();
        await factory.SeedSharedSecretClientWithSettingsAsync(
            BlueClientId,
            ClientSecret,
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretPost,
            new Dictionary<string, object> { [OpenIdSettingNames.ClaimShapers] = new[] { "blue" } },
            [],
            CancellationToken.None
        );
        await factory.SeedSharedSecretClientWithSettingsAsync(
            GreenClientId,
            ClientSecret,
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretPost,
            new Dictionary<string, object>
            {
                [OpenIdSettingNames.ClaimShapers] = new[] { "green" },
            },
            [],
            CancellationToken.None
        );
        await factory.SeedResourceServerWithClientGrantAsync(
            BlueClientId,
            "it-rs-blue",
            "https://blue.integration.test",
            [BlueScope],
            CancellationToken.None
        );
        await factory.SeedResourceServerWithClientGrantAsync(
            GreenClientId,
            "it-rs-green",
            "https://green.integration.test",
            [GreenScope],
            CancellationToken.None
        );
        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

        var blue = await GetColorAsync(client, BlueClientId, BlueScope, CancellationToken.None);
        var green = await GetColorAsync(client, GreenClientId, GreenScope, CancellationToken.None);

        Assert.Equal("blue", blue);
        Assert.Equal("green", green);
    }

    #endregion

    #region ManagementApi Tests

    [Fact]
    public async Task ManagementApi_ClientWithAnUnknownShaper_IsAProblemResponse()
    {
        await using var factory = new SelectionFactory();
        using var administrator = await factory.CreateAdministratorClientAsync(
            CancellationToken.None
        );
        var tenantApiPath = $"/api/tenants/{HostApplicationFactory.TenantId}";
        using var createResponse = await administrator.PostAsJsonAsync(
            $"{tenantApiPath}/clients",
            new
            {
                isDisabled = false,
                settings = new Dictionary<string, object>
                {
                    ["redirect_uris"] = new[] { "http://client.example/callback" },
                    ["token_endpoint_auth_method"] = OpenIdProtocol
                        .ClientAuthenticationMethods
                        .ClientSecretPost,
                },
            },
            CancellationToken.None
        );
        var createBody = await createResponse.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.True(createResponse.StatusCode == HttpStatusCode.Created, createBody);
        var clientId = JsonElement.Parse(createBody).GetProperty("clientId").GetString();
        Assert.NotNull(clientId);

        var operations = new[]
        {
            new
            {
                op = "add",
                path = $"/{OpenIdSettingNames.ClaimShapers}",
                value = new[] { "purple" },
            },
        };
        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            $"{tenantApiPath}/clients/{clientId}/settings"
        )
        {
            Content = new StringContent(
                JsonSerializer.Serialize(operations),
                SecureEncoding.UTF8,
                "application/json-patch+json"
            ),
        };
        using var response = await administrator.SendAsync(request, CancellationToken.None);

        var body = await response.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, body);
        var detail = JsonElement.Parse(body).GetProperty("detail").GetString();
        Assert.Contains("purple", detail, StringComparison.Ordinal);
    }

    #endregion
}
