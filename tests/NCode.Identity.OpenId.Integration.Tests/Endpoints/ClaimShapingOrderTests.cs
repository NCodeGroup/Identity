// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// Two claim shapers run in the order their relations declare, not the order they were registered. See ADR-1570.
public class ClaimShapingOrderTests
{
    private const string ClientId = "it-shaping-order-client";
    private const string ClientSecret = "shaping-order-client-secret-value";
    private const string TierClaim = "https://example.com/tier";
    private const string BadgeClaim = "https://example.com/badge";

    #region Scaffolding

    private sealed class FirstShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            context.Api.Set(TierClaim, "gold");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SecondShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            if (context.Api.TryGetValues(TierClaim, out var values) && values.Count > 0)
            {
                context.Api.Set(BadgeClaim, "badge-" + values[0]);
            }

            return ValueTask.CompletedTask;
        }
    }

    private static void Register<TShaper>(
        IServiceCollection serviceCollection,
        string name,
        IReadOnlyList<string> after
    )
        where TShaper : class, IClaimShaper
    {
        serviceCollection.AddSingleton<TShaper>();
        serviceCollection.AddSingleton(
            new ClaimShaperRegistration
            {
                Name = name,
                Stages = [ClaimShapingStages.AccessToken],
                After = [.. after],
                ShaperType = typeof(TShaper),
            }
        );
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

    #endregion

    #region ClientCredentials Tests

    [Fact]
    public async Task ClientCredentials_TwoShapers_RunInTheirDeclaredOrder()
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
        await using var derived = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(serviceCollection =>
            {
                Register<SecondShaper>(serviceCollection, "second", ["first"]);
                Register<FirstShaper>(serviceCollection, "first", []);
            })
        );
        var client = derived.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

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
        Assert.Equal("badge-gold", accessToken.GetProperty(BadgeClaim).GetString());
    }

    #endregion
}
