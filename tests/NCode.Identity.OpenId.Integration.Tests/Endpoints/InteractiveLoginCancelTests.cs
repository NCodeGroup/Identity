// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// A cancelled sign-in answers the parked authorization request with access_denied. See ADR-1062.
public class InteractiveLoginCancelTests
{
    private const string RedirectUri = "https://client.example/callback";

    [Fact]
    public async Task PostLogin_WhenTheEndUserCancels_AnswersTheClientWithAccessDenied()
    {
        const string clientId = "it-login-cancel";
        await using var factory = new HostApplicationFactory();
        await factory.SeedPublicClientAsync(clientId, [RedirectUri], CancellationToken.None);
        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

        var query =
            $"?client_id={Uri.EscapeDataString(clientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}"
            + "&response_type=code"
            + "&scope=openid"
            + "&state=abc123"
            + TestPkce.QueryParameters;
        using var authorizeResponse = await client.GetAsync("/oauth2/authorize" + query);

        Assert.Equal(HttpStatusCode.Redirect, authorizeResponse.StatusCode);
        var loginLocation = authorizeResponse.Headers.Location;
        Assert.NotNull(loginLocation);
        var loginUrl = new Uri(new Uri("http://localhost"), loginLocation);
        var returnUrl = HttpUtility.ParseQueryString(loginUrl.Query)["ReturnUrl"];
        Assert.False(string.IsNullOrEmpty(returnUrl), loginLocation.OriginalString);

        using var response = await InteractiveLogin.PostFormAsync(
            client,
            loginUrl.PathAndQuery,
            "/account/login",
            sessionCookie: null,
            new Dictionary<string, string> { ["action"] = "cancel", ["ReturnUrl"] = returnUrl },
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        var location = response.Headers.Location;
        Assert.NotNull(location);
        Assert.StartsWith(RedirectUri, location.OriginalString, StringComparison.Ordinal);
        var parameters = HttpUtility.ParseQueryString(location.Query);
        Assert.Equal("access_denied", parameters["error"]);
        Assert.Equal("abc123", parameters["state"]);
        Assert.Null(InteractiveLogin.ReadSessionCookie(response));
    }
}
