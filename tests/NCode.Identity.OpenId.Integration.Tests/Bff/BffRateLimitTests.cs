// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.AspNetCore;
using NCode.Identity.Bff;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Bff;

/// <summary>
/// Proves the <c>bff</c> rate-limit surface through a backend-for-frontend (BFF) host wired to the NCode OpenID
/// provider: its login route is refused per remote address, its forwarded remote API per signed-in user, each with
/// <c>429</c>, <c>Retry-After</c> and <c>Cache-Control: no-store</c>, a request that the anti-forgery checks or
/// authorization refuse counts by its remote address, a refused page navigation is answered with a page under the BFF's
/// security headers, a failed request that is re-executed for the host's error page counts once, and a request without
/// a remote address is not counted by the address limit. Its back-channel logout route is counted by the
/// <c>bff-backchannel-logout</c> surface's own limit, so a logout notification from an address over the address limit
/// still ends the session.
/// </summary>
public sealed class BffRateLimitTests
{
    #region Scaffolding

    private const string UserName = "bff-rate-limit-user";
    private const string Password = "bff-rate-limit-password";
    private const string RemoteAddress = "203.0.113.7";
    private const string OtherRemoteAddress = "203.0.113.8";
    private const string EndSessionPath = "/oauth2/end_session";
    private const string BackChannelLogoutPath = "/bff/backchannel-logout";
    private const string AuthorizationEndpoint =
        $"{HostApplicationFactory.TestServerIssuer}/oauth2/authorize?";

    // No server listens on the discard port, so a forwarded request is answered 502 and never reaches a remote API.
    private const string UnreachableDestination = "https://127.0.0.1:9/";

    private const string SessionCookieName =
        $"{BffDefaults.SessionCookieName}.{BffTestHost.FrontendName}";

    private static string LoginPath { get; } = $"{BffDefaults.EndpointPrefix}/login?returnUrl=%2F";

    private static (string Name, string Value) Antiforgery { get; } =
        (BffDefaults.AntiforgeryHeaderName, BffDefaults.AntiforgeryHeaderValue);

    private static IReadOnlyDictionary<string, object> ClientSettings { get; } =
        new Dictionary<string, object>
        {
            [OpenIdSettingNames.BackChannelLogoutUri] =
                $"https://bff.example{BackChannelLogoutPath}",
            [OpenIdSettingNames.BackChannelLogoutSessionRequired] = true,
        };

    /// <summary>
    /// Registers the BFF's client at the provider and starts a BFF host whose limits are set in
    /// <c>RateLimiting:Limits</c>, which reads each request's remote address from the
    /// <see cref="TestRemoteAddressStartupFilter.HeaderName"/> header and maps a remote API with the user's token.
    /// Registering the client starts the provider and sends its first request, so the timeouts of the BFF's protocol
    /// client never bound the provider's start.
    /// </summary>
    private static async ValueTask<BffTestHost> StartHostAsync(
        HostApplicationFactory factory,
        IReadOnlyDictionary<string, string?> limits,
        bool useSecurityHeaders,
        CancellationToken cancellationToken
    )
    {
        await factory.SeedSharedSecretClientWithSettingsAsync(
            BffTestHost.ClientId,
            BffTestHost.ClientSecret,
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic,
            ClientSettings,
            [BffTestHost.CallbackUri],
            cancellationToken
        );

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
            UseErrorPage = true,
            UseSecurityHeaders = useSecurityHeaders,
        };
        var coordination = BffTestHost.CreateCoordinationState();
        return await BffTestHost.StartAsync(factory, coordination, options, cancellationToken);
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
    /// Asserts that a login request passed the limits and reached the provider: it is redirected to the provider's
    /// authorization endpoint, not to the frontend's error page, as a login that fails is.
    /// </summary>
    private static void AssertAdmitted(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(
            AuthorizationEndpoint,
            response.Headers.Location?.OriginalString,
            StringComparison.Ordinal
        );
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

    private static HttpClient CreateBrowser(HostApplicationFactory factory) =>
        factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

    /// <summary>
    /// Signs the user in at the provider and through the BFF host, and returns the provider's session.
    /// </summary>
    private static async ValueTask<string> SignInAsync(
        HostApplicationFactory factory,
        BffTestHost host,
        CancellationToken cancellationToken
    )
    {
        await factory.SeedLocalAccountAsync(UserName, Password, cancellationToken);

        using var browser = CreateBrowser(factory);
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
        return providerSession;
    }

    /// <summary>
    /// Ends the user's session at the provider and returns the logout token the provider delivers to the BFF, which it
    /// sends on a background worker after the end-session response.
    /// </summary>
    private static async ValueTask<string> EndProviderSessionAsync(
        HostApplicationFactory factory,
        string providerSession,
        ConcurrentQueue<RecordedHttpExchange> deliveries,
        CancellationToken cancellationToken
    )
    {
        using var browser = CreateBrowser(factory);
        using var endSession = await InteractiveLogin.ConfirmEndSessionAsync(
            browser,
            EndSessionPath,
            providerSession,
            cancellationToken
        );
        Assert.Equal(HttpStatusCode.OK, endSession.StatusCode);

        var stopwatch = Stopwatch.StartNew();
        while (deliveries.IsEmpty && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }

        var delivery = Assert.Single(deliveries);
        var form = HttpUtility.ParseQueryString(delivery.Body ?? string.Empty);
        var logoutToken = form[OpenIdProtocol.Parameters.LogoutToken];
        Assert.False(string.IsNullOrEmpty(logoutToken));
        return logoutToken;
    }

    private static async ValueTask<HttpResponseMessage> PostBackChannelLogoutAsync(
        BffTestHost host,
        string logoutToken,
        CancellationToken cancellationToken
    )
    {
        using var form = new FormUrlEncodedContent(
            new Dictionary<string, string> { [OpenIdProtocol.Parameters.LogoutToken] = logoutToken }
        );
        return await host.SendAsync(
            HttpMethod.Post,
            BackChannelLogoutPath,
            form,
            [(TestRemoteAddressStartupFilter.HeaderName, RemoteAddress)],
            cancellationToken
        );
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
            AssertAdmitted(admitted);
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

        AssertAdmitted(other);
    }

    [Fact]
    public async Task Login_WhenTheRequestsHaveNoRemoteAddress_LeavesThemUncountedByTheAddressLimit()
    {
        await using var factory = new HostApplicationFactory();
        var limits = new Dictionary<string, string?> { [BffRateLimits.Address] = "1" };
        await using var host = await StartHostAsync(factory, limits, false, CancellationToken.None);

        for (var i = 0; i < 3; ++i)
        {
            using var response = await GetLoginAsync(host, null, null, CancellationToken.None);
            AssertAdmitted(response);
        }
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
        AssertAdmitted(admitted);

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
    public async Task RemoteApi_WhenTheAntiforgeryChecksRefuseARequest_CountsItByItsAddress()
    {
        await using var factory = new HostApplicationFactory();
        var limits = new Dictionary<string, string?> { [BffRateLimits.Address] = "1" };
        await using var host = await StartHostAsync(factory, limits, false, CancellationToken.None);
        List<(string Name, string Value)> headers =
        [
            (TestRemoteAddressStartupFilter.HeaderName, RemoteAddress),
        ];
        using var withoutHeader = await host.SendAsync(
            HttpMethod.Get,
            BffTestHost.RemoteApiPath,
            headers,
            CancellationToken.None
        );
        Assert.Equal(HttpStatusCode.Forbidden, withoutHeader.StatusCode);

        using var refused = await host.SendAsync(
            HttpMethod.Get,
            BffTestHost.RemoteApiPath,
            headers,
            CancellationToken.None
        );

        await AssertTooManyRequestsProblemAsync(refused, CancellationToken.None);
    }

    [Fact]
    public async Task ApiToken_WhenAnAddressSendsForgedSessionCookies_CountsThemAndStopsReadingTheirSessions()
    {
        // The BFF deletes the cookie of a session its store doesn't hold, so an answer that deletes no cookie proves
        // that the refused request's session was not read.
        await using var factory = new HostApplicationFactory();
        var limits = new Dictionary<string, string?> { [BffRateLimits.Address] = "1" };
        await using var host = await StartHostAsync(factory, limits, false, CancellationToken.None);
        var forgedSession = new string('A', 43);
        List<(string Name, string Value)> headers =
        [
            Antiforgery,
            (TestRemoteAddressStartupFilter.HeaderName, RemoteAddress),
            ("Cookie", $"{SessionCookieName}={forgedSession}"),
        ];
        using var withoutSession = await host.SendAsync(
            HttpMethod.Get,
            BffTestHost.ApiTokenPath,
            headers,
            CancellationToken.None
        );
        Assert.Equal(HttpStatusCode.Unauthorized, withoutSession.StatusCode);
        Assert.True(withoutSession.Headers.Contains("Set-Cookie"));

        using var refused = await host.SendAsync(
            HttpMethod.Get,
            BffTestHost.ApiTokenPath,
            headers,
            CancellationToken.None
        );

        await AssertTooManyRequestsProblemAsync(refused, CancellationToken.None);
        Assert.False(refused.Headers.Contains("Set-Cookie"));
    }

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

    #region Error Page Tests

    [Fact]
    public async Task FailingApi_WhenItsRequestIsReExecutedForTheErrorPage_CountsOnceAndServesThePage()
    {
        // The error page takes the bff surface and a signed-in user, so a second count would refuse its first request.
        await using var factory = new HostApplicationFactory();
        var limits = new Dictionary<string, string?>
        {
            [BffRateLimits.Address] = "1",
            [BffRateLimits.User] = "1",
        };
        await using var host = await StartHostAsync(factory, limits, false, CancellationToken.None);
        await SignInAsync(factory, host, CancellationToken.None);
        List<(string Name, string Value)> headers =
        [
            Antiforgery,
            (TestRemoteAddressStartupFilter.HeaderName, RemoteAddress),
        ];

        using var failed = await host.SendAsync(
            HttpMethod.Get,
            BffTestHost.FailingApiPath,
            headers,
            CancellationToken.None
        );
        using var refused = await host.SendAsync(
            HttpMethod.Get,
            BffTestHost.FailingApiPath,
            headers,
            CancellationToken.None
        );

        var body = await failed.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(BffTestHost.ErrorPageBody, body);
        await AssertTooManyRequestsProblemAsync(refused, CancellationToken.None);
    }

    #endregion

    #region Back-Channel Logout Tests

    [Fact]
    public async Task BackChannelLogout_WhenItsAddressIsOverTheAddressLimit_EndsTheSession()
    {
        var deliveries = new ConcurrentQueue<RecordedHttpExchange>();
        await using var factory = new HostApplicationFactory
        {
            BackChannelLogoutExchanges = deliveries,
        };
        var limits = new Dictionary<string, string?> { [BffRateLimits.Address] = "1" };
        await using var host = await StartHostAsync(factory, limits, false, CancellationToken.None);
        var providerSession = await SignInAsync(factory, host, CancellationToken.None);
        using var first = await GetLoginAsync(host, RemoteAddress, null, CancellationToken.None);
        using var refused = await GetLoginAsync(host, RemoteAddress, null, CancellationToken.None);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var logoutToken = await EndProviderSessionAsync(
            factory,
            providerSession,
            deliveries,
            CancellationToken.None
        );

        using var backChannel = await PostBackChannelLogoutAsync(
            host,
            logoutToken,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.OK, backChannel.StatusCode);
        using var user = await host.SendAsync(
            HttpMethod.Get,
            $"{BffDefaults.EndpointPrefix}/user",
            [Antiforgery],
            CancellationToken.None
        );
        Assert.Equal(HttpStatusCode.Unauthorized, user.StatusCode);
    }

    [Fact]
    public async Task BackChannelLogout_WhenAnAddressIsOverTheBackChannelLogoutLimit_IsRefusedWithRetryAfterAndNoStore()
    {
        await using var factory = new HostApplicationFactory();
        var limits = new Dictionary<string, string?> { [BffRateLimits.BackChannelLogout] = "1" };
        await using var host = await StartHostAsync(factory, limits, false, CancellationToken.None);
        using var rejected = await PostBackChannelLogoutAsync(
            host,
            "not-a-logout-token",
            CancellationToken.None
        );
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        using var refused = await PostBackChannelLogoutAsync(
            host,
            "not-a-logout-token",
            CancellationToken.None
        );

        await AssertTooManyRequestsProblemAsync(refused, CancellationToken.None);
    }

    #endregion
}
