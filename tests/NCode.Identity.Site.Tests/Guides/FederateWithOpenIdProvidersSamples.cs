// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Connections.OpenIdConnect;
using NCode.Identity.OpenId.Management.Contracts.Connections;
using NCode.Identity.Server;

namespace NCode.Identity.Site.Guides;

public class FederateWithOpenIdProvidersSamples
{
    [Fact]
    public void FederateWithOpenIdProvidersRegisterSample_Runs()
    {
        var builder = WebApplication.CreateBuilder();
        var identityServer = builder.Services.AddIdentityServer();

        // begin-snippet: FederateWithOpenIdProvidersRegister
        identityServer.OpenIdClientLibraryBuilder.AddOpenIdConnectConnections();
        // end-snippet

        Assert.Contains(
            builder.Services,
            x =>
                x.ServiceType == typeof(IConnectionStrategy)
                && x.ImplementationType?.Name == "OpenIdConnectConnectionStrategy"
        );
    }

    [Fact]
    public async Task FederateWithOpenIdProvidersCreateSample_Runs()
    {
        // begin-snippet: FederateWithOpenIdProvidersCreate
        var options = new Dictionary<string, object>
        {
            ["issuer"] = "https://acme.okta.com/oauth2/default",
            ["client_id"] = "0oa1b2c3d4e5f6g7h8i9",
            ["client_authentication_method"] = "client_secret_basic",
            ["scopes"] = new[] { "openid", "profile", "email" },
            ["claim_mapping"] = new Dictionary<string, object>
            {
                ["trusted_email_domains"] = new[] { "acme.example" },
            },
        };
        var request = new CreateConnectionRequest
        {
            Name = "okta",
            DisplayName = "Acme Okta",
            Strategy = "oidc",
            Options = JsonSerializer.SerializeToElement(options),
        };

        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            "https://id.example.com/api/tenants/acme/connections"
        );
        message.Content = JsonContent.Create(request, options: JsonSerializerOptions.Web);
        // end-snippet

        var body = await message.Content.ReadAsStringAsync();
        Assert.Contains("\"strategy\":\"oidc\"", body, StringComparison.Ordinal);
        Assert.Contains(
            "\"issuer\":\"https://acme.okta.com/oauth2/default\"",
            body,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void FederateWithOpenIdProvidersEntraSample_Runs()
    {
        // begin-snippet: FederateWithOpenIdProvidersEntra
        var options = new Dictionary<string, object>
        {
            ["issuer"] =
                "https://login.microsoftonline.com/11111111-2222-3333-4444-555555555555/v2.0",
            ["client_id"] = "66666666-7777-8888-9999-000000000000",
            ["client_authentication_method"] = "client_secret_post",
            ["claim_mapping"] = new Dictionary<string, object>
            {
                ["claims"] = new Dictionary<string, string[]>
                {
                    ["name"] = ["name"],
                    ["email"] = ["preferred_username"],
                },
                ["trusted_email_domains"] = new[] { "acme.example" },
                ["trust_unmarked_email"] = true,
            },
        };
        // end-snippet

        var element = JsonSerializer.SerializeToElement(options);
        var mapping = element.GetProperty("claim_mapping");
        Assert.True(mapping.GetProperty("trust_unmarked_email").GetBoolean());
        Assert.Equal(
            "preferred_username",
            mapping.GetProperty("claims").GetProperty("email")[0].GetString()
        );
    }

    [Fact]
    public void FederateWithOpenIdProvidersPresentedSample_Runs()
    {
        // begin-snippet: FederateWithOpenIdProvidersPresented
        var presentedTokens = new Dictionary<string, object>
        {
            ["uses"] = new[] { "subject_token", "assertion" },
            ["audiences"] = new Dictionary<string, string[]>
            {
                ["api://partner-backend"] = ["acme-exchange"],
            },
        };
        // end-snippet

        var element = JsonSerializer.SerializeToElement(presentedTokens);
        Assert.Equal(2, element.GetProperty("uses").GetArrayLength());
        Assert.Equal(
            "acme-exchange",
            element
                .GetProperty("audiences")
                .GetProperty("api://partner-backend")[0]
                .GetString()
        );
    }
}
