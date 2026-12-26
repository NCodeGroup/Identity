// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

/// <summary>
/// Verifies the <c>security_profiles</c> mechanism end to end: selecting <c>fapi2</c> tightens a client's effective
/// settings through the merge lattice, so weak (<c>client_secret</c>) authentication is rejected while a non-profiled
/// client with the same credentials succeeds; and a profile selected at the platform binds every client below it, which
/// can add a profile but never clear or replace one.
/// </summary>
public class TokenEndpointSecurityProfileTests
{
    private const string ClientSecret = "confidential-secret-value-0123456789";
    private const string TokenPath = "/oauth2/token";
    private const string DiscoveryPath = "/.well-known/openid-configuration";

    private static string[] StrongAuthMethods { get; } =
    [
        OpenIdProtocol.ClientAuthenticationMethods.PrivateKeyJwt,
        OpenIdProtocol.ClientAuthenticationMethods.TlsClientAuth,
        OpenIdProtocol.ClientAuthenticationMethods.SelfSignedTlsClientAuth,
    ];

    private static HttpClient CreateClient(HostApplicationFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static FormUrlEncodedContent ClientSecretPostBody(string clientId) =>
        new(
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.ClientCredentials,
                ["scope"] = TestPlatformSettingsProvider.ApiScope,
                ["client_id"] = clientId,
                ["client_secret"] = ClientSecret,
            }
        );

    private static async ValueTask SeedClientCredentialsClientAsync(
        HostApplicationFactory factory,
        string clientId,
        IReadOnlyCollection<string> securityProfiles,
        CancellationToken cancellationToken
    )
    {
        await factory.SeedConfidentialClientWithSecurityProfilesAsync(
            clientId,
            ClientSecret,
            securityProfiles,
            [OpenIdProtocol.GrantTypes.ClientCredentials],
            cancellationToken
        );
        await factory.SeedResourceServerWithClientGrantAsync(
            clientId,
            $"{clientId}-rs-api",
            $"https://api.{clientId}.integration.test",
            [TestPlatformSettingsProvider.ApiScope],
            cancellationToken
        );
    }

    private static async ValueTask<string?> GetErrorDescriptionAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken
    )
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var jsonElement = JsonElement.Parse(body);
        return jsonElement.TryGetProperty("error_description", out var description)
            ? description.GetString()
            : null;
    }

    [Fact]
    public async Task PostToken_ClientSecretPost_WithoutProfile_ReturnsAccessToken()
    {
        const string clientId = "it-profile-baseline";

        await using var factory = new HostApplicationFactory();
        await SeedClientCredentialsClientAsync(factory, clientId, [], CancellationToken.None);

        var client = CreateClient(factory);
        using var response = await client.PostAsync(TokenPath, ClientSecretPostBody(clientId));

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
    }

    [Fact]
    public async Task PostToken_ClientSecretPost_UnderFapi2_Returns400()
    {
        const string clientId = "it-profile-fapi2";

        await using var factory = new HostApplicationFactory();
        await SeedClientCredentialsClientAsync(
            factory,
            clientId,
            [OpenIdConstants.SecurityProfiles.Fapi2],
            CancellationToken.None
        );

        var client = CreateClient(factory);
        using var response = await client.PostAsync(TokenPath, ClientSecretPostBody(clientId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var jsonElement = JsonElement.Parse(body);
        Assert.Equal(
            OpenIdProtocol.ErrorCodes.InvalidClient,
            jsonElement.GetProperty("error").GetString()
        );
    }

    [Fact]
    public async Task PostToken_ClientSecretPost_UnderFapi1Advanced_Returns400()
    {
        const string clientId = "it-profile-fapi1-advanced";

        await using var factory = new HostApplicationFactory();
        await SeedClientCredentialsClientAsync(
            factory,
            clientId,
            [OpenIdConstants.SecurityProfiles.Fapi1Advanced],
            CancellationToken.None
        );

        var client = CreateClient(factory);
        using var response = await client.PostAsync(TokenPath, ClientSecretPostBody(clientId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var jsonElement = JsonElement.Parse(body);
        Assert.Equal(
            OpenIdProtocol.ErrorCodes.InvalidClient,
            jsonElement.GetProperty("error").GetString()
        );
    }

    [Fact]
    public async Task PostToken_WhenStoredProfileIsNotRegistered_IsRefusedRatherThanServedWithoutIt()
    {
        const string clientId = "it-profile-unknown";

        await using var factory = new HostApplicationFactory();
        // The store is written directly, past every entry point that would reject the misspelled profile name.
        await SeedClientCredentialsClientAsync(
            factory,
            clientId,
            ["fapi-2"],
            CancellationToken.None
        );

        var client = CreateClient(factory);
        using var response = await client.PostAsync(TokenPath, ClientSecretPostBody(clientId));

        var body = await response.Content.ReadAsStringAsync();
        Assert.False(response.IsSuccessStatusCode, body);
        Assert.DoesNotContain("access_token", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostToken_WhenTheSelectedProfilesImposeNoRequirement_ReturnsAccessToken()
    {
        const string clientId = "it-profile-permissive";

        await using var factory = new ProfiledHostApplicationFactory(PermissiveProfile.Name);
        await SeedClientCredentialsClientAsync(factory, clientId, [], CancellationToken.None);

        var client = CreateClient(factory);
        using var response = await client.PostAsync(TokenPath, ClientSecretPostBody(clientId));

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
    }

    [Fact]
    public async Task PostToken_WhenThePlatformSelectsAProfile_AClientSelectingNoneIsStillBoundByIt()
    {
        const string clientId = "it-profile-platform-mandated";

        await using var factory = new ProfiledHostApplicationFactory(RefusingProfile.Name);
        await SeedClientCredentialsClientAsync(factory, clientId, [], CancellationToken.None);

        var client = CreateClient(factory);
        using var response = await client.PostAsync(TokenPath, ClientSecretPostBody(clientId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errorDescription = await GetErrorDescriptionAsync(response, CancellationToken.None);
        Assert.Equal(RefusingRequirement.Description, errorDescription);
    }

    [Fact]
    public async Task PostToken_WhenAClientSelectsAnotherProfile_ThePlatformProfileStillApplies()
    {
        const string clientId = "it-profile-platform-and-client";

        await using var factory = new ProfiledHostApplicationFactory(RefusingProfile.Name);
        await SeedClientCredentialsClientAsync(
            factory,
            clientId,
            [PermissiveProfile.Name],
            CancellationToken.None
        );

        var client = CreateClient(factory);
        using var response = await client.PostAsync(TokenPath, ClientSecretPostBody(clientId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errorDescription = await GetErrorDescriptionAsync(response, CancellationToken.None);
        Assert.Equal(RefusingRequirement.Description, errorDescription);
    }

    [Fact]
    public async Task GetDiscovery_WhenThePlatformSelectsFapi2_AdvertisesItsCeilings()
    {
        await using var factory = new ProfiledHostApplicationFactory(
            OpenIdConstants.SecurityProfiles.Fapi2
        );

        var client = CreateClient(factory);
        using var response = await client.GetAsync(DiscoveryPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var jsonElement = JsonElement.Parse(body);
        var metadata = jsonElement;
        Assert.True(metadata.GetProperty("require_pushed_authorization_requests").GetBoolean());
        var authMethods = metadata
            .GetProperty("token_endpoint_auth_methods_supported")
            .EnumerateArray()
            .Select(method => method.GetString() ?? string.Empty)
            .ToList();
        Assert.NotEmpty(authMethods);
        Assert.All(authMethods, method => Assert.Contains(method, StrongAuthMethods));
    }

    [Fact]
    public async Task GetDiscovery_WhenThePlatformSelectsFapi1Advanced_AdvertisesItsCeilings()
    {
        await using var factory = new ProfiledHostApplicationFactory(
            OpenIdConstants.SecurityProfiles.Fapi1Advanced
        );

        var client = CreateClient(factory);
        using var response = await client.GetAsync(DiscoveryPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var jsonElement = JsonElement.Parse(body);
        var metadata = jsonElement;
        Assert.True(metadata.GetProperty("require_pushed_authorization_requests").GetBoolean());
        Assert.True(
            metadata.GetProperty("tls_client_certificate_bound_access_tokens").GetBoolean()
        );
        var authMethods = ReadStrings(metadata, "token_endpoint_auth_methods_supported");
        Assert.NotEmpty(authMethods);
        Assert.All(authMethods, method => Assert.Contains(method, StrongAuthMethods));
        Assert.Equal(
            [OpenIdProtocol.CodeChallengeMethods.S256],
            ReadStrings(metadata, "code_challenge_methods_supported")
        );
        Assert.Equal(
            [OpenIdProtocol.ResponseTypes.Code],
            ReadStrings(metadata, "response_types_supported")
        );
        string[] fapi1SigningAlgorithms = ["PS256", "ES256"];
        var signingAlgorithms = ReadStrings(metadata, "id_token_signing_alg_values_supported");
        Assert.NotEmpty(signingAlgorithms);
        Assert.All(signingAlgorithms, alg => Assert.Contains(alg, fapi1SigningAlgorithms));
    }

    [Fact]
    public async Task GetDiscovery_WhenThePersistedPlatformSelectsFapi2_AdvertisesItsCeilings()
    {
        await using var factory = new HostApplicationFactory
        {
            PersistedPlatformSettings = new Dictionary<string, object>
            {
                ["security_profiles"] = (string[])[OpenIdConstants.SecurityProfiles.Fapi2],
            },
        };

        var client = CreateClient(factory);
        using var response = await client.GetAsync(DiscoveryPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var jsonElement = JsonElement.Parse(body);
        Assert.True(jsonElement.GetProperty("require_pushed_authorization_requests").GetBoolean());
    }

    #region Scaffolding

    private static List<string> ReadStrings(JsonElement metadata, string name) =>
        metadata
            .GetProperty(name)
            .EnumerateArray()
            .Select(value => value.GetString() ?? string.Empty)
            .ToList();

    /// <summary>
    /// A host whose platform settings select the supplied security profiles, with two test profiles registered.
    /// </summary>
    private sealed class ProfiledHostApplicationFactory(params string[] platformProfiles)
        : HostApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            var configuration = platformProfiles.Select(
                (profileName, index) =>
                    KeyValuePair.Create<string, string?>(
                        $"OpenId:Platform:Settings:security_profiles:{index}",
                        profileName
                    )
            );
            builder.ConfigureAppConfiguration(configurationBuilder =>
                configurationBuilder.AddInMemoryCollection(configuration)
            );

            builder.ConfigureTestServices(serviceCollection =>
            {
                serviceCollection.TryAddEnumerable(
                    ServiceDescriptor.Singleton<ISecurityProfile, RefusingProfile>()
                );
                serviceCollection.TryAddEnumerable(
                    ServiceDescriptor.Singleton<ISecurityProfile, PermissiveProfile>()
                );
            });
        }
    }

    private sealed class RefusingProfile : ISecurityProfile
    {
        public const string Name = "it-refusing";

        public string ProfileName => Name;

        public IReadOnlyCollection<ISecurityProfileRequirement> Requirements { get; } =
        [new RefusingRequirement()];

        public void ApplyCeilingSettings(ISecurityProfileCeilingBuilder ceiling) { }

        public void ApplyDefaultSettings(ISecurityProfileDefaultsBuilder defaults) { }
    }

    private sealed class PermissiveProfile : ISecurityProfile
    {
        public const string Name = "it-permissive";

        public string ProfileName => Name;

        public IReadOnlyCollection<ISecurityProfileRequirement> Requirements { get; } = [];

        public void ApplyCeilingSettings(ISecurityProfileCeilingBuilder ceiling) { }

        public void ApplyDefaultSettings(ISecurityProfileDefaultsBuilder defaults) { }
    }

    private sealed class RefusingRequirement : ITokenRequestProfileRequirement
    {
        public const string Description = "The it-refusing profile refuses every token request.";

        public ValueTask EvaluateAsync(
            TokenRequestProfileContext context,
            CancellationToken cancellationToken
        ) => throw context.OpenIdContext.ErrorFactory.InvalidRequest(Description).AsException();
    }

    #endregion
}
