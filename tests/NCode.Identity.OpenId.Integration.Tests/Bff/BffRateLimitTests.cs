// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.AspNetCore;
using NCode.Identity.Bff;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Bff;

/// <summary>
/// Proves the <c>bff</c> rate-limit surface through a backend-for-frontend (BFF) host wired to the NCode OpenID
/// provider: its login route is refused per remote address, its forwarded remote API per signed-in user, each with
/// <c>429</c>, <c>Retry-After</c> and <c>Cache-Control: no-store</c>, a refused page navigation is answered with a page
/// under the BFF's security headers, and a request without a remote address is not counted by the address limit.
/// </summary>
public sealed class BffRateLimitTests
{
    #region Scaffolding

    private const string UserName = "bff-rate-limit-user";
    private const string Password = "bff-rate-limit-password";
    private const string RemoteAddress = "203.0.113.7";
    private const string OtherRemoteAddress = "203.0.113.8";

    // No server listens on the discard port, so a forwarded request is answered 502 and never reaches a remote API.
    private const string UnreachableDestination = "https://127.0.0.1:9/";

    private static string LoginPath { get; } = $"{BffDefaults.EndpointPrefix}/login?returnUrl=%2F";

    private static (string Name, string Value) Antiforgery { get; } =
        (BffDefaults.AntiforgeryHeaderName, BffDefaults.AntiforgeryHeaderValue);

    /// <summary>
    /// Starts a BFF host whose limits are set in <c>RateLimiting:Limits</c>, which reads each request's remote address
    /// from the <see cref="TestRemoteAddressStartupFilter.HeaderName"/> header and maps a remote API with the user's
    /// token.
    /// </summary>
    private static ValueTask<BffTestHost> StartHostAsync(
        HostApplicationFactory factory,
        IReadOnlyDictionary<string, string?> limits,
        bool useSecurityHeaders,
        CancellationToken cancellationToken
    )
    {
        var configuration = limits.ToDictionary(
            pair => $"RateLimiting:Limits:{pair.Key}",
            pair => pair.Value,
            StringComparer.Ordinal
        );
        var options = new BffTestHostOptions
        {
            ExtraConfiguration = configuration,
            ConfigureServices = serviceCollection =>
                serviceCollection.AddSingleton<IStartupFilter, TestRemoteAddressStartupFilter>(),
            RemoteApiDestination = UnreachableDestination,
            UseSecurityHeaders = useSecurityHeaders,
        };
        var coordination = BffTestHost.CreateCoordinationState();
        return BffTestHost.StartAsync(factory, coordination, options, cancellationToken);
    }

    private static ValueTask<HttpResponseMessage> GetLoginAsync(
        BffTestHost host,
        string? remoteAddress,
        string? fetchMode,
        CancellationToken cancellationToken
    )
    {
        List<(string Name, string Value)> headers = [];
        if (remoteAddress is not null)
            headers.Add((TestRemoteAddressStartupFilter.HeaderName, remoteAddress));
        if (fetchMode is not null)
            headers.Add(("Sec-Fetch-Mode", fetchMode));

        return host.SendAsync(HttpMethod.Get, LoginPath, headers, cancellationToken);
    }

    /// <summary>
    /// Asserts that a response is the gate's refusal of a request over a rate limit: <c>429</c>, a <c>Retry-After</c>
    /// within the minute window, <c>Cache-Control: no-store</c>, and the gate's problem document, whose
    /// <c>retryAfterSeconds</c> member repeats <c>Retry-After</c>.
    /// </summary>
    private static async ValueTask AssertTooManyRequestsProblemAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken
    )
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.TooManyRequests, body);
        var retryAfter = response.Headers.RetryAfter?.Delta;
        Assert.NotNull(retryAfter);
        Assert.InRange(retryAfter.Value, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(120));
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var document = JsonElement.Parse(body);
        Assert.Equal(429, document.GetProperty("status").GetInt32());
        Assert.Equal("Too Many Requests", document.GetProperty("title").GetString());
        Assert.Equal(
            "The request is over a rate limit. Retry it after the wait Retry-After gives.",
            document.GetProperty("detail").GetString()
        );
        var retryAfterSeconds = document.GetProperty(RetryAfterProblem.MemberName).GetInt64();
        Assert.Equal((long)retryAfter.Value.TotalSeconds, retryAfterSeconds);
    }

    private static async ValueTask SignInAsync(
        HostApplicationFactory factory,
        BffTestHost host,
        CancellationToken cancellationToken
    )
    {
        await factory.SeedLocalAccountAsync(UserName, Password, cancellationToken);
        await factory.SeedSharedSecretClientWithSettingsAsync(
            BffTestHost.ClientId,
            BffTestHost.ClientSecret,
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic,
            new Dictionary<string, object>(),
            [BffTestHost.CallbackUri],
            cancellationToken
        );

        using var browser = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );
        var providerSession = await InteractiveLogin.SignInAsync(
            browser,
            UserName,
            Password,
            cancellationToken
        );

        var loginPath =
            $"{LoginPath}&{OpenIdProtocol.Parameters.Prompt}={OpenIdProtocol.PromptTypes.None}";
        using var login = await host.SendAsync(HttpMethod.Get, loginPath, [], cancellationToken);
        var authorizeUri = login.Headers.Location;
        Assert.NotNull(authorizeUri);

        using var authorizeRequest = new HttpRequestMessage(HttpMethod.Get, authorizeUri);
        authorizeRequest.Headers.Add(
            "Cookie",
            $"{InteractiveLogin.SessionCookieName}={providerSession}"
        );
        using var authorize = await browser.SendAsync(authorizeRequest, cancellationToken);
        var callbackUri = authorize.Headers.Location;
        Assert.NotNull(callbackUri);

        using var callback = await host.SendAsync(
            HttpMethod.Get,
            callbackUri.PathAndQuery,
            [],
            cancellationToken
        );
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
    }

    #endregion

    #region Login Tests

    [Fact]
    public async Task Login_WhenAnAddressIsOverTheAddressLimit_IsRefusedWithRetryAfterAndNoStore()
    {
        await using var factory = new HostApplicationFactory();
        var limits = new Dictionary<string, string?> { [BffRateLimits.Address] = "2" };
        await using var host = await StartHostAsync(factory, limits, false, CancellationToken.None);

        // The third request is over the limit whether or not the minute rolls over between the requests: the previous
        // window's count weighs almost fully at the start of the next one.
        for (var i = 0; i < 2; ++i)
        {
            using var admitted = await GetLoginAsync(
                host,
                RemoteAddress,
                null,
                CancellationToken.None
            );
            Assert.Equal(HttpStatusCode.Redirect, admitted.StatusCode);
        }

        using var refused = await GetLoginAsync(host, RemoteAddress, null, CancellationToken.None);

        await AssertTooManyRequestsProblemAsync(refused, CancellationToken.None);
    }

    [Fact]
    public async Task Login_WhenAnotherAddressIsOverTheAddressLimit_IsAdmitted()
    {
        await using var factory = new HostApplicationFactory();
        var limits = new Dictionary<string, string?> { [BffRateLimits.Address] = "1" };
        await using var host = await StartHostAsync(factory, limits, false, CancellationToken.None);
        using var first = await GetLoginAsync(host, RemoteAddress, null, CancellationToken.None);
        using var refused = await GetLoginAsync(host, RemoteAddress, null, CancellationToken.None);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);

        using var other = await GetLoginAsync(
            host,
            OtherRemoteAddress,
            null,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.Redirect, other.StatusCode);
    }

    [Fact]
    public async Task Login_WhenTheRequestsHaveNoRemoteAddress_LeavesThemUncountedByTheAddressLimit()
    {
        await using var factory = new HostApplicationFactory();
        var limits = new Dictionary<string, string?> { [BffRateLimits.Address] = "1" };
        await using var host = await StartHostAsync(factory, limits, false, CancellationToken.None);

        var statusCodes = new List<HttpStatusCode>();
        for (var i = 0; i < 3; ++i)
        {
            using var response = await GetLoginAsync(host, null, null, CancellationToken.None);
            statusCodes.Add(response.StatusCode);
        }

        Assert.Equal(
            [HttpStatusCode.Redirect, HttpStatusCode.Redirect, HttpStatusCode.Redirect],
            statusCodes
        );
    }

    [Fact]
    public async Task Login_WhenARefusedRequestIsAPageNavigation_AnswersThePageUnderTheBffSecurityHeaders()
    {
        await using var factory = new HostApplicationFactory();
        var limits = new Dictionary<string, string?> { [BffRateLimits.Address] = "1" };
        await using var host = await StartHostAsync(factory, limits, true, CancellationToken.None);
        using var admitted = await GetLoginAsync(
            host,
            RemoteAddress,
            "navigate",
            CancellationToken.None
        );
        Assert.Equal(HttpStatusCode.Redirect, admitted.StatusCode);

        using var refused = await GetLoginAsync(
            host,
            RemoteAddress,
            "navigate",
            CancellationToken.None
        );

        var body = await refused.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.NotNull(refused.Headers.RetryAfter?.Delta);
        NoStoreAssert.IsNoStore(refused);
        Assert.Equal("text/html", refused.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            "default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'",
            Assert.Single(refused.Headers.GetValues("Content-Security-Policy"))
        );
        Assert.Equal(
            "same-origin",
            Assert.Single(refused.Headers.GetValues("Cross-Origin-Opener-Policy"))
        );
        Assert.Contains("<title>Too Many Requests</title>", body, StringComparison.Ordinal);
    }

    #endregion

    #region Remote API Tests

    [Fact]
    public async Task RemoteApi_WhenASignedInUserIsOverTheUserLimit_IsRefusedWithRetryAfterAndNoStore()
    {
        await using var factory = new HostApplicationFactory();
        var limits = new Dictionary<string, string?> { [BffRateLimits.User] = "1" };
        await using var host = await StartHostAsync(factory, limits, false, CancellationToken.None);
        await SignInAsync(factory, host, CancellationToken.None);
        using var forwarded = await host.SendAsync(
            HttpMethod.Get,
            BffTestHost.RemoteApiPath,
            [Antiforgery],
            CancellationToken.None
        );
        Assert.Equal(HttpStatusCode.BadGateway, forwarded.StatusCode);

        using var refused = await host.SendAsync(
            HttpMethod.Get,
            BffTestHost.RemoteApiPath,
            [Antiforgery],
            CancellationToken.None
        );

        await AssertTooManyRequestsProblemAsync(refused, CancellationToken.None);
    }

    #endregion
}
