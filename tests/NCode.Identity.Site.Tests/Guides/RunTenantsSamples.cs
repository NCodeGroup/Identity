// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net.Http.Json;
using System.Text.Json;
using NCode.Identity.OpenId.Management.Contracts.Tenants;

namespace NCode.Identity.Site.Guides;

public class RunTenantsSamples
{
    [Fact]
    public async Task RunTenantsCreateSample_Runs()
    {
        // begin-snippet: RunTenantsCreate
        var settings = new { };
        var request = new CreateTenantRequest
        {
            TenantId = "acme",
            DisplayName = "Acme",
            Issuer = "https://acme.id.example.com",
            IsDisabled = false,
            Settings = JsonSerializer.SerializeToElement(settings),
        };

        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            "https://id.example.com/api/teams/acme-team/tenants"
        );
        message.Content = JsonContent.Create(request, options: JsonSerializerOptions.Web);
        // end-snippet

        var body = await message.Content.ReadAsStringAsync();
        Assert.Contains("\"tenantId\":\"acme\"", body, StringComparison.Ordinal);
    }
}
