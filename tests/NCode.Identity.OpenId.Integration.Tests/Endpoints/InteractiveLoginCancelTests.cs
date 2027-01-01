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
    private const string State = "abc123";
    private const string LoginPath = "/account/login";

    [Fact]
    public async Task PostLogin_WhenTheEndUserCancels_AnswersTheClientWithAccessDenied()
    {
        const string clientId = "it-login-cancel";
        await using var factory = new HostApplicationFactory();
        await factory.SeedPublicClientAsync(clientId, [RedirectUri], CancellationToken.None);
        var client = CreateClient(factory);

        var query =
            $"?{OpenIdProtocol.Parameters.ClientId}={Uri.EscapeDataString(clientId)}"
            + $"&{OpenIdProtocol.Parameters.RedirectUri}={Uri.EscapeDataString(RedirectUri)}"
            + $"&{OpenIdProtocol.Parameters.ResponseType}={OpenIdProtocol.ResponseTypes.Code}"
            + $"&{OpenIdProtocol.Parameters.Scope}={OpenIdProtocol.ScopeTypes.OpenId}"
            + $"&{OpenIdProtocol.Parameters.State}={State}"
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
            LoginPath,
            sessionCookie: null,
            new Dictionary<string, string> { ["action"] = "cancel", ["ReturnUrl"] = returnUrl },
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        var location = response.Headers.Location;
        Assert.NotNull(location);
        Assert.StartsWith(RedirectUri, location.OriginalString, StringComparison.Ordinal);
        var parameters = HttpUtility.ParseQueryString(location.Query);
        Assert.Equal(
            OpenIdProtocol.ErrorCodes.AccessDenied,
            parameters[OpenIdProtocol.Parameters.ErrorCode]
        );
        Assert.Equal(State, parameters[OpenIdProtocol.Parameters.State]);
        Assert.Null(InteractiveLogin.ReadSessionCookie(response));
    }

    [Fact]
    public async Task PostLogin_WhenTheEndUserCancelsWithNoParkedRequest_RedirectsHome()
    {
        // A return URL that holds no continuation state parks no authorization request.
        const string returnUrl = "/account";
        await using var factory = new HostApplicationFactory();
        var client = CreateClient(factory);

        using var response = await InteractiveLogin.PostFormAsync(
            client,
            $"{LoginPath}?ReturnUrl={Uri.EscapeDataString(returnUrl)}",
            LoginPath,
            sessionCookie: null,
            new Dictionary<string, string> { ["action"] = "cancel", ["ReturnUrl"] = returnUrl },
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location?.OriginalString);
        Assert.Null(InteractiveLogin.ReadSessionCookie(response));
    }

    private static HttpClient CreateClient(HostApplicationFactory factory) =>
        factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );
}
