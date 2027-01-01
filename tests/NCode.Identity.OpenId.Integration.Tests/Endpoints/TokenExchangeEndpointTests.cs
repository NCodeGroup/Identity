// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

public class TokenExchangeEndpointTests
{
    private const string ClientId = "it-tx-client";
    private const string ClientSecret = "confidential-secret-value";
    private const string ApiClientId = "it-tx-api-client";
    private const string UserName = "it-tx-user";
    private const string Password = "it-tx-password";

    // The platform ceiling lists the grants the test client uses; token exchange is not in the library baseline.
    private static Dictionary<string, string?> Configuration { get; } =
        new()
        {
            ["OpenId:Platform:Settings:grant_types_supported:0"] = OpenIdProtocol
                .GrantTypes
                .ClientCredentials,
            ["OpenId:Platform:Settings:grant_types_supported:1"] = OpenIdProtocol
                .GrantTypes
                .TokenExchange,
            ["OpenId:Platform:Settings:grant_types_supported:2"] = OpenIdProtocol
                .GrantTypes
                .RefreshToken,
            ["OpenId:Platform:Settings:grant_types_supported:3"] = OpenIdProtocol
                .GrantTypes
                .Password,
        };

    #region Helpers

    // Seeds a client that signs the user in and exchanges tokens, and accepts the connections of the given names, or
    // every enabled one without names.
    private static async ValueTask SeedExchangingClientAsync(
        HostApplicationFactory factory,
        string clientId,
        string apiIdentifier,
        IReadOnlyList<string>? allowedConnections,
        CancellationToken cancellationToken
    )
    {
        var settings = new Dictionary<string, object>
        {
            ["grant_types_supported"] = new[]
            {
                OpenIdProtocol.GrantTypes.Password,
                OpenIdProtocol.GrantTypes.TokenExchange,
                OpenIdProtocol.GrantTypes.RefreshToken,
            },
            ["token_exchange_allow_refresh_token"] = true,
        };
        if (allowedConnections is not null)
            settings["allowed_connections"] = allowedConnections;

        await factory.SeedSharedSecretClientWithSettingsAsync(
            clientId,
            ClientSecret,
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretPost,
            settings,
            [],
            cancellationToken
        );
        await factory.SeedResourceServerWithClientGrantAsync(
            clientId,
            $"{clientId}-api",
            apiIdentifier,
            [TestPlatformSettingsProvider.ApiScope],
            cancellationToken
        );
    }

    private static async ValueTask DisableLocalConnectionAsync(
        HostApplicationFactory factory,
        CancellationToken cancellationToken
    )
    {
        using var scope = factory.CreateTenantScope();
        var storeManagerFactory = scope.ServiceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        var connection = await HostApplicationFactory.GetLocalConnectionAsync(
            storeManager,
            cancellationToken
        );
        connection.IsEnabled = false;
        await storeManager.GetStore<IConnectionStore>().UpdateAsync(connection, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);
    }

    private static async ValueTask<(HttpStatusCode StatusCode, JsonElement Body)> PostTokenAsync(
        HttpClient client,
        string clientId,
        Dictionary<string, string> parameters,
        CancellationToken cancellationToken
    )
    {
        using var content = new FormUrlEncodedContent(
            new Dictionary<string, string>(parameters)
            {
                ["client_id"] = clientId,
                ["client_secret"] = ClientSecret,
            }
        );
        using var response = await client.PostAsync("/oauth2/token", content, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return (response.StatusCode, JsonElement.Parse(body));
    }

    // Signs the user in through the local connection and gets the access token an exchange presents.
    private static async ValueTask<string> GetUserTokenAsync(
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        var (statusCode, body) = await PostTokenAsync(
            client,
            ClientId,
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.Password,
                ["username"] = UserName,
                ["password"] = Password,
                ["scope"] = TestPlatformSettingsProvider.ApiScope,
            },
            cancellationToken
        );
        Assert.True(statusCode == HttpStatusCode.OK, body.GetRawText());
        var accessToken = body.GetProperty("access_token").GetString();
        Assert.NotNull(accessToken);
        return accessToken;
    }

    private static ValueTask<(HttpStatusCode StatusCode, JsonElement Body)> ExchangeAsync(
        HttpClient client,
        string clientId,
        string subjectToken,
        string requestedTokenType,
        string? connection,
        CancellationToken cancellationToken
    )
    {
        var parameters = new Dictionary<string, string>
        {
            ["grant_type"] = OpenIdProtocol.GrantTypes.TokenExchange,
            ["subject_token"] = subjectToken,
            ["subject_token_type"] = OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            ["requested_token_type"] = requestedTokenType,
        };
        if (connection is not null)
            parameters["connection"] = connection;

        return PostTokenAsync(client, clientId, parameters, cancellationToken);
    }

    private static void AssertRefused(
        HttpStatusCode statusCode,
        JsonElement body,
        string error,
        string description
    )
    {
        Assert.True(statusCode == HttpStatusCode.BadRequest, body.GetRawText());
        Assert.Equal(error, body.GetProperty("error").GetString());
        Assert.Equal(description, body.GetProperty("error_description").GetString());
    }

    #endregion

    #region Connection Tests

    [Fact]
    public async Task PostToken_WhenTheClientListsTheSubjectsConnection_ExchangesTheToken()
    {
        await using var factory = new ConfiguredHostApplicationFactory(Configuration);
        await SeedExchangingClientAsync(
            factory,
            ClientId,
            "https://api.integration.test",
            ["local"],
            CancellationToken.None
        );
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        using var client = factory.CreateClient();
        var userToken = await GetUserTokenAsync(client, CancellationToken.None);

        var (statusCode, body) = await ExchangeAsync(
            client,
            ClientId,
            userToken,
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            connection: "local",
            CancellationToken.None
        );

        Assert.True(statusCode == HttpStatusCode.OK, body.GetRawText());
    }

    // The client lists both connections, so the request alone rules out the one the subject signed in through.
    [Fact]
    public async Task PostToken_WhenTheRequestNamesAnotherConnection_ReturnsInvalidRequest()
    {
        await using var factory = new ConfiguredHostApplicationFactory(Configuration);
        await SeedExchangingClientAsync(
            factory,
            ClientId,
            "https://api.integration.test",
            ["local", "other"],
            CancellationToken.None
        );
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        using var client = factory.CreateClient();
        var userToken = await GetUserTokenAsync(client, CancellationToken.None);

        var (statusCode, body) = await ExchangeAsync(
            client,
            ClientId,
            userToken,
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            connection: "other",
            CancellationToken.None
        );

        AssertRefused(
            statusCode,
            body,
            "invalid_request",
            "The end-user's connection does not match the requested connection."
        );
    }

    // The API the user's token is for exchanges it, as a client of its own that accepts another connection.
    [Fact]
    public async Task PostToken_WhenTheClientDoesNotListTheSubjectsConnection_ReturnsInvalidRequest()
    {
        await using var factory = new ConfiguredHostApplicationFactory(Configuration);
        await SeedExchangingClientAsync(
            factory,
            ClientId,
            ApiClientId,
            ["local"],
            CancellationToken.None
        );
        await SeedExchangingClientAsync(
            factory,
            ApiClientId,
            "https://downstream.integration.test",
            ["other"],
            CancellationToken.None
        );
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        using var client = factory.CreateClient();
        var userToken = await GetUserTokenAsync(client, CancellationToken.None);

        var (statusCode, body) = await ExchangeAsync(
            client,
            ApiClientId,
            userToken,
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            connection: null,
            CancellationToken.None
        );

        AssertRefused(
            statusCode,
            body,
            "invalid_request",
            "The end-user's connection is not allowed according to the client's settings."
        );
    }

    [Fact]
    public async Task PostToken_WhenTheSubjectsConnectionIsDisabled_RefusesTheExchangeAndTheRefresh()
    {
        await using var factory = new ConfiguredHostApplicationFactory(Configuration);
        await SeedExchangingClientAsync(
            factory,
            ClientId,
            "https://api.integration.test",
            allowedConnections: null,
            CancellationToken.None
        );
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        using var client = factory.CreateClient();
        var userToken = await GetUserTokenAsync(client, CancellationToken.None);
        var (grantedStatusCode, grantedBody) = await ExchangeAsync(
            client,
            ClientId,
            userToken,
            OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
            connection: null,
            CancellationToken.None
        );
        Assert.True(grantedStatusCode == HttpStatusCode.OK, grantedBody.GetRawText());
        var refreshToken = grantedBody.GetProperty("refresh_token").GetString();
        Assert.NotNull(refreshToken);

        await DisableLocalConnectionAsync(factory, CancellationToken.None);
        var (exchangeStatusCode, exchangeBody) = await ExchangeAsync(
            client,
            ClientId,
            userToken,
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            connection: null,
            CancellationToken.None
        );
        var (refreshStatusCode, refreshBody) = await PostTokenAsync(
            client,
            ClientId,
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.RefreshToken,
                ["refresh_token"] = refreshToken,
            },
            CancellationToken.None
        );

        AssertRefused(
            exchangeStatusCode,
            exchangeBody,
            "invalid_request",
            "The end-user's connection is unknown or disabled."
        );
        AssertRefused(
            refreshStatusCode,
            refreshBody,
            "access_denied",
            "The end-user's connection is unknown or disabled."
        );
    }

    #endregion

    #region Acting Client Tests

    // See RFC 8693 §2.2.2.
    // See ADR-1466.
    [Fact]
    public async Task PostToken_WhenTheSubjectTokenIsAClientCredentialsAccessToken_ReturnsInvalidRequest()
    {
        await using var factory = new ConfiguredHostApplicationFactory(Configuration);
        await factory.SeedConfidentialClientAsync(
            ClientId,
            ClientSecret,
            [OpenIdProtocol.GrantTypes.ClientCredentials, OpenIdProtocol.GrantTypes.TokenExchange],
            CancellationToken.None
        );
        await factory.SeedResourceServerWithClientGrantAsync(
            ClientId,
            "it-rs-api",
            "https://api.integration.test",
            [TestPlatformSettingsProvider.ApiScope],
            CancellationToken.None
        );

        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }
        );

        using var credentialsContent = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.ClientCredentials,
                ["client_id"] = ClientId,
                ["client_secret"] = ClientSecret,
                ["scope"] = TestPlatformSettingsProvider.ApiScope,
            }
        );
        using var credentialsResponse = await client.PostAsync("/oauth2/token", credentialsContent);
        var credentialsBody = await credentialsResponse.Content.ReadAsStringAsync();
        Assert.True(credentialsResponse.StatusCode == HttpStatusCode.OK, credentialsBody);
        var accessToken = JsonElement
            .Parse(credentialsBody)
            .GetProperty("access_token")
            .GetString();
        Assert.False(string.IsNullOrEmpty(accessToken));

        // The token names the client's own principal, which no exchange accepts.
        using var exchangeContent = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.TokenExchange,
                ["client_id"] = ClientId,
                ["client_secret"] = ClientSecret,
                ["subject_token"] = accessToken,
                ["subject_token_type"] = OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            }
        );
        using var exchangeResponse = await client.PostAsync("/oauth2/token", exchangeContent);

        var exchangeBody = await exchangeResponse.Content.ReadAsStringAsync();
        Assert.True(exchangeResponse.StatusCode == HttpStatusCode.BadRequest, exchangeBody);

        var root = JsonElement.Parse(exchangeBody);
        Assert.Equal("invalid_request", root.GetProperty("error").GetString());
        Assert.Contains(
            "represents a client acting for itself",
            root.GetProperty("error_description").GetString()
        );
    }

    #endregion
}
