// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

/// <summary>
/// Guards the request-pipeline ordering the interactive login surface depends on: ASP.NET Core
/// antiforgery tokens are claims-bound, so <c>UseAntiforgery</c> must run AFTER
/// <c>UseAuthentication</c>/<c>UseAuthorization</c>. The host registers a single cookie scheme,
/// which ASP.NET Core promotes to the default authenticate scheme — so once an interactive session
/// cookie exists, every request (including the login page) authenticates the user and the login form's
/// antiforgery token is minted bound to that user. If antiforgery validation runs before
/// authentication, the POST is validated against an anonymous user and fails with
/// "The provided antiforgery token was meant for a different claims-based user than the current user".
/// </summary>
public class InteractiveLoginAntiforgeryTests
{
    private const string UserName = "admin";
    private const string Password = "dev-password";
    private const string ReturnUrl = "/foo";

    private const string InteractiveCookieName = "__Host-NCode.Identity.Interactive";
    private const string AntiforgeryRequestCookieName = "__Host-XSRF-TOKEN";
    private const string AntiforgeryFieldName = "__RequestVerificationToken";
    private const string AntiforgeryCookiePrefix = "__Host-NCode.Identity.Antiforgery";

    [Fact]
    public async Task PostLogin_WhenAntiforgeryTokenMintedUnderAnExistingSessionCookie_Succeeds()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);

        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

        var (firstRequestToken, firstCookieToken) = await GetAntiforgeryTokensAsync(
            client,
            sessionCookie: null,
            CancellationToken.None
        );
        using var firstLogin = await PostLoginAsync(
            client,
            firstRequestToken,
            firstCookieToken,
            sessionCookie: null,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.Found, firstLogin.StatusCode);
        var sessionCookie = ReadSetCookieValue(firstLogin, InteractiveCookieName);
        Assert.NotNull(sessionCookie);

        var (secondRequestToken, secondCookieToken) = await GetAntiforgeryTokensAsync(
            client,
            (InteractiveCookieName, sessionCookie),
            CancellationToken.None
        );
        using var secondLogin = await PostLoginAsync(
            client,
            secondRequestToken,
            secondCookieToken,
            (InteractiveCookieName, sessionCookie),
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.Found, secondLogin.StatusCode);
        Assert.Equal(ReturnUrl, secondLogin.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task GetLogin_OnPlainHttp_AppendsTheRequestTokenCookieAsSecure()
    {
        await using var factory = new HostApplicationFactory();
        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

        using var response = await client.GetAsync(
            $"/account/login?ReturnUrl={Uri.EscapeDataString(ReturnUrl)}"
        );

        // A __Host- cookie without Secure is dropped by a browser, so it is Secure even on a plain-HTTP request.
        Assert.True(response.Headers.TryGetValues("Set-Cookie", out var cookies));
        var setCookie = Assert.Single(
            cookies,
            cookie =>
                cookie.StartsWith($"{AntiforgeryRequestCookieName}=", StringComparison.Ordinal)
        );
        var attributes = setCookie.Split(';').Skip(1).Select(x => x.Trim().ToLowerInvariant());
        Assert.Contains("secure", attributes);
    }

    private static async ValueTask<(
        string? RequestToken,
        string? CookieToken
    )> GetAntiforgeryTokensAsync(
        HttpClient client,
        (string Name, string? Value)? sessionCookie,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/account/login?ReturnUrl={Uri.EscapeDataString(ReturnUrl)}"
        );
        AppendCookies(request, sessionCookie);

        using var response = await client.SendAsync(request, cancellationToken);

        var requestToken = ReadSetCookieValue(response, AntiforgeryRequestCookieName);
        var cookieToken = ReadSetCookieRaw(response, AntiforgeryCookiePrefix);
        return (requestToken, cookieToken);
    }

    private static async ValueTask<HttpResponseMessage> PostLoginAsync(
        HttpClient client,
        string? requestToken,
        string? cookieToken,
        (string Name, string? Value)? sessionCookie,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/account/login");

        var cookies = new List<string>();
        if (cookieToken is not null)
        {
            cookies.Add(cookieToken);
        }
        if (requestToken is not null)
        {
            cookies.Add($"{AntiforgeryRequestCookieName}={Uri.EscapeDataString(requestToken)}");
        }
        if (sessionCookie is { Value: { } sessionValue })
        {
            cookies.Add($"{sessionCookie.Value.Name}={sessionValue}");
        }
        request.Headers.Add("Cookie", string.Join("; ", cookies));

        request.Content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["username"] = UserName,
                ["password"] = Password,
                ["ReturnUrl"] = ReturnUrl,
                [AntiforgeryFieldName] = requestToken ?? string.Empty,
            }
        );

        return await client.SendAsync(request, cancellationToken);
    }

    private static void AppendCookies(
        HttpRequestMessage request,
        (string Name, string? Value)? sessionCookie
    )
    {
        if (sessionCookie is { Value: { } value })
        {
            request.Headers.Add("Cookie", $"{sessionCookie.Value.Name}={value}");
        }
    }

    private static string? ReadSetCookieValue(HttpResponseMessage response, string name)
    {
        var raw = ReadSetCookieRaw(response, name);
        if (raw is null)
        {
            return null;
        }

        var value = raw[(raw.IndexOf('=') + 1)..];
        return Uri.UnescapeDataString(value);
    }

    private static string? ReadSetCookieRaw(HttpResponseMessage response, string namePrefix)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            return null;
        }

        foreach (var cookie in cookies)
        {
            var firstPart = cookie.Split(';')[0];
            if (firstPart.StartsWith(namePrefix, StringComparison.Ordinal))
            {
                return firstPart;
            }
        }

        return null;
    }
}
