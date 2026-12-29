// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net.Http.Headers;

namespace NCode.Identity.Site.Guides;

public class CallTheManagementApiSamples
{
    [Fact]
    public void CallTheManagementApiCallerSample_Runs()
    {
        // begin-snippet: CallTheManagementApiCaller
        static HttpRequestMessage CreateCallerRequest(string accessToken)
        {
            var message = new HttpRequestMessage(
                HttpMethod.Get,
                "https://id.example.com/api/me"
            );
            message.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                accessToken
            );
            return message;
        }
        // end-snippet

        using var message = CreateCallerRequest("access-token");

        Assert.Equal("Bearer", message.Headers.Authorization?.Scheme);
    }
}
