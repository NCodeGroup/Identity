// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net.Http.Json;
using System.Text.Json;
using NCode.Identity.OpenId.Management.Contracts.Secrets;

namespace NCode.Identity.Site.Guides;

public class ManageKeysSamples
{
    [Fact]
    public async Task ManageKeysRotateSample_Runs()
    {
        // begin-snippet: ManageKeysRotate
        var request = new RotateTenantKeyRequest { HandOverNow = true };

        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            "https://id.example.com/api/tenants/acme/secrets/{secretId}/rotate"
        );
        message.Content = JsonContent.Create(request, options: JsonSerializerOptions.Web);
        // end-snippet

        var body = await message.Content.ReadAsStringAsync();
        Assert.Contains("\"handOverNow\":true", body, StringComparison.Ordinal);
    }
}
