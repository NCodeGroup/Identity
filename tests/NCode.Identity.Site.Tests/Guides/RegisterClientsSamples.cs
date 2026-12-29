// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net.Http.Json;
using System.Text.Json;
using NCode.Identity.OpenId.Management.Contracts.Clients;

namespace NCode.Identity.Site.Guides;

public class RegisterClientsSamples
{
    [Fact]
    public async Task RegisterClientsCreateSample_Runs()
    {
        // begin-snippet: RegisterClientsCreate
        var settings = new Dictionary<string, object>
        {
            ["client_name"] = "Acme web",
            ["redirect_uris"] = new[] { "https://app.acme.example/callback" },
            ["token_endpoint_auth_method"] = "private_key_jwt",
        };
        var request = new CreateClientRequest
        {
            ClientId = "acme-web",
            IsDisabled = false,
            Settings = JsonSerializer.SerializeToElement(settings),
        };

        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            "https://id.example.com/api/tenants/acme/clients"
        );
        message.Content = JsonContent.Create(request, options: JsonSerializerOptions.Web);
        // end-snippet

        var body = await message.Content.ReadAsStringAsync();
        Assert.Contains("\"clientId\":\"acme-web\"", body, StringComparison.Ordinal);
    }
}
