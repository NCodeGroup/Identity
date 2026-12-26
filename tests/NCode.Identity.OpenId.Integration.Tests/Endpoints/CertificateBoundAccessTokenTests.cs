// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

/// <summary>
/// Verifies that a server's support for certificate-bound access tokens (RFC 8705 §3.3) is advertised in discovery
/// and never forces a client to bind: only a client that requires binding (RFC 8705 §3.4) has its tokens bound.
/// </summary>
public class CertificateBoundAccessTokenTests
{
    private const string TokenPath = "/oauth2/token";
    private const string DiscoveryPath = "/.well-known/openid-configuration";
    private const string ClientSecret = "confidential-secret-value";
    private const string DiscoveryMember = "tls_client_certificate_bound_access_tokens";

    private static ConfiguredHostApplicationFactory CreateSupportingFactory() =>
        new(
            new Dictionary<string, string?>
            {
                ["OpenId:Platform:Settings:tls_client_certificate_bound_access_tokens"] = "true",
            }
        );

    private static HttpClient CreateClient(HostApplicationFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task PostToken_WhenTheServerSupportsBindingAndTheClientDoesNotRequireIt_IssuesABearerTokenWithoutACertificate()
    {
        const string clientId = "it-cbat-optional";

        await using var factory = CreateSupportingFactory();
        await factory.SeedConfidentialClientAsync(
            clientId,
            ClientSecret,
            [OpenIdProtocol.GrantTypes.ClientCredentials],
            CancellationToken.None
        );
        await factory.SeedResourceServerWithClientGrantAsync(
            clientId,
            $"{clientId}-rs-api",
            $"https://api.{clientId}.integration.test",
            [TestPlatformSettingsProvider.ApiScope],
            CancellationToken.None
        );

        var client = CreateClient(factory);
        using var content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.ClientCredentials,
                ["scope"] = TestPlatformSettingsProvider.ApiScope,
                ["client_id"] = clientId,
                ["client_secret"] = ClientSecret,
            }
        );
        using var response = await client.PostAsync(TokenPath, content);

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);

        var jsonElement = JsonElement.Parse(body);
        Assert.Equal(
            OpenIdProtocol.TokenTypes.Bearer,
            jsonElement.GetProperty("token_type").GetString()
        );
    }

    [Fact]
    public async Task GetDiscovery_WhenTheServerSupportsBinding_AdvertisesIt()
    {
        await using var factory = CreateSupportingFactory();

        var client = CreateClient(factory);
        using var response = await client.GetAsync(DiscoveryPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var jsonElement = JsonElement.Parse(body);
        Assert.True(jsonElement.GetProperty(DiscoveryMember).GetBoolean());
    }

    [Fact]
    public async Task GetDiscovery_ByDefault_DoesNotAdvertiseBinding()
    {
        await using var factory = new HostApplicationFactory();

        var client = CreateClient(factory);
        using var response = await client.GetAsync(DiscoveryPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var jsonElement = JsonElement.Parse(body);
        Assert.False(jsonElement.GetProperty(DiscoveryMember).GetBoolean());
    }
}
