// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Host;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Connections;

// A redirect connection signs a user in through a single-use transaction bound to the browser, and its callback runs
// the finalization every sign-in runs (ADR-1562).
public class RedirectSignInTests
{
    private const string ConnectionName = "corp";
    private const string ClientId = "it-redirect-client";
    private const string RedirectUri = "https://client.example/callback";
    private const string ReturnUrl = "/foo";
    private const string Subject = "upstream-subject-1";
    private const string LoginPath = "/account/login";
    private const string LoginCodePath = "/account/login/code";
    private const string LoginEnrollPath = "/account/login/enroll";
    private const string EnrollKind = "test-enroll";
    private const string StartPath = "/account/connections/corp/start";
    private const string CallbackPath = "/account/connections/corp/callback";
    private const string RedirectSignInCookieName =
        "__Host-NCode.Identity.Interactive.RedirectSignIn";
    private const string PendingCookieName = "__Host-NCode.Identity.Interactive.PendingSignIn";
    private const string AntiforgeryRequestCookieName = "__Host-XSRF-TOKEN";
    private const string AntiforgeryFieldName = "__RequestVerificationToken";
    private const string AntiforgeryCookiePrefix = "__Host-NCode.Identity.Antiforgery";
    private const string ReplayFieldName = "redirect_sign_in_replay";
    private const string TestKind = "test-challenge";
    private const string TestResponse = "424242";

    #region Scaffolding

    // A registered challenge that reaches every identity: a kind that is neither standalone nor raises the
    // authentication context, which is what email_mfa_required asks for (ADR-1566).
    private sealed class ReachingSecondFactor(string kind = TestKind, bool isStandalone = false)
        : IInteractiveSecondFactor
    {
        public string Kind => kind;

        public int Order => 1;

        public bool RequiresScript => false;

        public bool IsStandalone => isStandalone;

        public bool RaisesAuthenticationContext => isStandalone;

        public IReadOnlyList<string> AuthenticationMethods { get; } = ["otp"];

        public ValueTask<string?> GetScriptOptionsOrDefaultAsync(
            OpenIdContext openIdContext,
            ResolvedConnection connection,
            ClaimsPrincipal principal,
            string flowId,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult<string?>(null);

        public bool IsEnabled(ResolvedConnection connection) => true;

        public string GetDisplayName(InteractiveLocale locale) => "Test challenge";

        public ValueTask<InteractiveSecondFactorState> GetStateAsync(
            OpenIdContext openIdContext,
            ResolvedConnection connection,
            ClaimsPrincipal principal,
            CancellationToken cancellationToken
        ) =>
            ValueTask.FromResult(
                InteractiveSecondFactorState.Create(holdsCredential: false, canComplete: true)
            );

        public ValueTask<InteractiveSecondFactorBeginResult> BeginAsync(
            OpenIdContext openIdContext,
            ResolvedConnection connection,
            ClaimsPrincipal principal,
            InteractiveLocale locale,
            CancellationToken cancellationToken
        ) =>
            ValueTask.FromResult(
                InteractiveSecondFactorBeginResult.Accepted("test-flow", isDelivered: false)
            );

        public ValueTask<InteractiveSecondFactorCompleteResult> CompleteAsync(
            OpenIdContext openIdContext,
            ResolvedConnection connection,
            ClaimsPrincipal principal,
            string flowId,
            Secret<char> response,
            CancellationToken cancellationToken
        )
        {
            var isRight = response.FixedTimeEquals(TestResponse);
            return ValueTask.FromResult(
                isRight
                    ? InteractiveSecondFactorCompleteResult.Accepted(["otp"])
                    : InteractiveSecondFactorCompleteResult.Refused("invalid_code")
            );
        }
    }

    // An enroller that can enroll any principal, which the shipped enrollers cannot for an upstream one; the enrollment
    // itself is never reached.
    private sealed class EnrollingEnroller : IInteractiveSecondFactorEnroller
    {
        public string Kind => EnrollKind;

        public bool RequiresScript => false;

        public int MaxNameLength => 64;

        public string GetDisplayName(InteractiveLocale locale) => "Test enrollment";

        public ValueTask<bool> CanEnrollAsync(
            InteractiveSecondFactorEnrollmentContext context,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult(true);

        public ValueTask<InteractiveSecondFactorEnrollmentResult> BeginAsync(
            InteractiveSecondFactorEnrollmentContext context,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public ValueTask<InteractiveSecondFactorSetup?> GetSetupOrDefaultAsync(
            InteractiveSecondFactorEnrollmentContext context,
            string enrollmentId,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public ValueTask<InteractiveSecondFactorEnrollmentResult> ConfirmAsync(
            InteractiveSecondFactorEnrollmentContext context,
            string enrollmentId,
            Secret<char> response,
            string name,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();
    }

    // Seeds the tenant settings first, because the tenant reads them when it is first served, then the client the tests
    // park authorization requests for and the redirect connection, whose identifier it returns.
    private static async ValueTask<string> SeedAsync(
        RedirectConnectionApplicationFactory factory,
        IReadOnlyDictionary<string, object>? tenantSettings,
        string[] allowedConnections,
        bool isEnabled,
        string strategyName,
        CancellationToken cancellationToken
    )
    {
        if (tenantSettings is not null)
            await factory.SeedTenantSettingsAsync(tenantSettings, cancellationToken);

        await factory.SeedPublicClientWithSettingsAsync(
            ClientId,
            new Dictionary<string, object> { ["allowed_connections"] = allowedConnections },
            [RedirectUri],
            cancellationToken
        );

        var connectionId = $"cid-{Guid.NewGuid():N}";
        using var scope = factory.CreateTenantScope();
        var storeManagerFactory = scope.ServiceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        await storeManager
            .GetStore<IConnectionStore>()
            .AddAsync(
                new PersistedConnectionBuilder
                {
                    TenantId = HostApplicationFactory.TenantId,
                    ConnectionId = connectionId,
                    Name = ConnectionName,
                    Strategy = strategyName,
                    DisplayName = "Corp",
                    IsEnabled = isEnabled,
                    Options = JsonElement.Parse("{}"),
                }.Build(),
                cancellationToken
            );
        await storeManager.SaveChangesAsync(cancellationToken);
        return connectionId;
    }

    private static ValueTask<string> SeedAsync(
        RedirectConnectionApplicationFactory factory,
        CancellationToken cancellationToken
    ) =>
        SeedAsync(
            factory,
            tenantSettings: null,
            ["local", ConnectionName],
            isEnabled: true,
            TestRedirectConnectionStrategy.StrategyName,
            cancellationToken
        );

    private static async ValueTask DisableConnectionAsync(
        HostApplicationFactory factory,
        string connectionId,
        CancellationToken cancellationToken
    )
    {
        using var scope = factory.CreateTenantScope();
        var storeManagerFactory = scope.ServiceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IConnectionStore>();
        var connection = await store.GetOrDefaultAsync(connectionId, cancellationToken);
        Assert.NotNull(connection);
        connection.IsEnabled = false;
        await store.UpdateAsync(connection, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);
    }

    private static async ValueTask ReplaceConnectionAsync(
        HostApplicationFactory factory,
        string connectionId,
        CancellationToken cancellationToken
    )
    {
        using var scope = factory.CreateTenantScope();
        var storeManagerFactory = scope.ServiceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IConnectionStore>();
        await store.RemoveAsync(connectionId, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);

        // The name is unique, so the removal is saved before the connection is added again.
        await store.AddAsync(
            new PersistedConnectionBuilder
            {
                TenantId = HostApplicationFactory.TenantId,
                ConnectionId = $"cid-{Guid.NewGuid():N}",
                Name = ConnectionName,
                Strategy = TestRedirectConnectionStrategy.StrategyName,
                DisplayName = "Corp",
                IsEnabled = true,
                Options = JsonElement.Parse("{}"),
            }.Build(),
            cancellationToken
        );
        await storeManager.SaveChangesAsync(cancellationToken);
    }

    private static async ValueTask AllowConnectionsAsync(
        HostApplicationFactory factory,
        string[] allowedConnections,
        CancellationToken cancellationToken
    )
    {
        using var scope = factory.CreateTenantScope();
        var storeManagerFactory = scope.ServiceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IClientStore>();
        var client = await store.GetOrDefaultAsync(ClientId, cancellationToken);
        Assert.NotNull(client);
        client.Settings.Value = JsonSerializer.SerializeToElement(
            new Dictionary<string, object>
            {
                ["redirect_uris"] = new[] { RedirectUri },
                ["token_endpoint_auth_method"] = OpenIdProtocol.ClientAuthenticationMethods.None,
                ["allowed_connections"] = allowedConnections,
            }
        );
        await store.UpdateSettingsAsync(client.Settings, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);
    }

    private static HttpClient CreateClient(WebApplicationFactory<HostApiMarker> factory) =>
        factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

    private static Uri ReadLocation(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        return new Uri(new Uri("http://localhost"), response.Headers.Location.OriginalString);
    }

    private static List<(string Name, string Value)> ReadCookies(HttpResponseMessage response)
    {
        List<(string Name, string Value)> cookies = [];
        if (!response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            return cookies;

        foreach (var setCookie in setCookies)
        {
            var pair = setCookie.Split(';')[0];
            var separator = pair.IndexOf('=');
            if (separator > 0)
                cookies.Add((pair[..separator], pair[(separator + 1)..]));
        }

        return cookies;
    }

    // Parks an authorization request of the client and returns the continue URL the login page is asked to return to.
    private static ValueTask<string> ParkAuthorizationRequestAsync(
        HttpClient client,
        CancellationToken cancellationToken
    ) => ParkAuthorizationRequestAsync(client, extraQuery: string.Empty, cancellationToken);

    // Parks an authorization request that carries the extra query text, such as a connection parameter.
    private static async ValueTask<string> ParkAuthorizationRequestAsync(
        HttpClient client,
        string extraQuery,
        CancellationToken cancellationToken
    )
    {
        var query =
            $"?client_id={Uri.EscapeDataString(ClientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}"
            + "&response_type=code&scope=openid&state=abc123"
            + TestPkce.QueryParameters
            + extraQuery;
        using var response = await client.GetAsync("/oauth2/authorize" + query, cancellationToken);
        var location = ReadLocation(response);
        Assert.Equal(LoginPath, location.AbsolutePath);
        var returnUrl = HttpUtility.ParseQueryString(location.Query)["ReturnUrl"];
        Assert.NotNull(returnUrl);
        Assert.NotEmpty(returnUrl);
        return returnUrl;
    }

    private static ValueTask<HttpResponseMessage> PostStartAsync(
        HttpClient client,
        string returnUrl,
        CancellationToken cancellationToken
    ) =>
        InteractiveLogin.PostFormAsync(
            client,
            $"{LoginPath}?ReturnUrl={Uri.EscapeDataString(returnUrl)}",
            StartPath,
            sessionCookie: null,
            new Dictionary<string, string> { ["ReturnUrl"] = returnUrl },
            cancellationToken
        );

    // Begins a sign-in through the connection in a browser that holds no cookie, and returns the state the provider is
    // sent and the secret the browser's cookie holds.
    private static async ValueTask<(string State, string BrowserSecret)> StartAsync(
        HttpClient client,
        string returnUrl,
        CancellationToken cancellationToken
    )
    {
        using var response = await PostStartAsync(client, returnUrl, cancellationToken);
        var location = ReadLocation(response);
        Assert.Equal(
            TestRedirectConnectionStrategy.AuthorizeEndpoint,
            location.GetLeftPart(UriPartial.Path)
        );
        var state = HttpUtility.ParseQueryString(location.Query)["state"];
        Assert.NotNull(state);
        var browserSecret = InteractiveLogin.ReadCookie(response, RedirectSignInCookieName);
        Assert.NotNull(browserSecret);
        return (state, browserSecret);
    }

    private static string CreateCallbackQuery(string state) =>
        $"?state={Uri.EscapeDataString(state)}&sub={Uri.EscapeDataString(Subject)}";

    private static async ValueTask<HttpResponseMessage> GetCallbackAsync(
        HttpClient client,
        string query,
        string? browserSecret,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, CallbackPath + query);
        if (browserSecret is not null)
            request.Headers.Add("Cookie", $"{RedirectSignInCookieName}={browserSecret}");

        return await client.SendAsync(request, cancellationToken);
    }

    private static async ValueTask<HttpResponseMessage> PostCallbackAsync(
        HttpClient client,
        IReadOnlyDictionary<string, string> fields,
        string? browserSecret,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, CallbackPath);
        if (browserSecret is not null)
            request.Headers.Add("Cookie", $"{RedirectSignInCookieName}={browserSecret}");

        request.Content = new FormUrlEncodedContent(fields);
        return await client.SendAsync(request, cancellationToken);
    }

    private static async ValueTask<HttpResponseMessage> PostCodeAsync(
        HttpClient client,
        string pendingCookie,
        string code,
        CancellationToken cancellationToken
    )
    {
        using var page = await client.GetAsync(LoginPath, cancellationToken);
        var pageCookies = ReadCookies(page);
        var requestToken = pageCookies.Single(cookie =>
            cookie.Name == AntiforgeryRequestCookieName
        );
        var cookieToken = pageCookies.Single(cookie =>
            cookie.Name.StartsWith(AntiforgeryCookiePrefix, StringComparison.Ordinal)
        );

        using var request = new HttpRequestMessage(HttpMethod.Post, LoginCodePath);
        List<string> cookies =
        [
            $"{cookieToken.Name}={cookieToken.Value}",
            $"{requestToken.Name}={requestToken.Value}",
            $"{PendingCookieName}={pendingCookie}",
        ];
        request.Headers.Add("Cookie", string.Join("; ", cookies));

        var requestTokenValue = Uri.UnescapeDataString(requestToken.Value);
        request.Content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["code"] = code,
                ["action"] = "verify",
                [AntiforgeryFieldName] = requestTokenValue,
            }
        );
        return await client.SendAsync(request, cancellationToken);
    }

    // Reads the principal the session cookie carries, as the host's cookie scheme reads it.
    private static ClaimsPrincipal ReadSessionPrincipal(
        WebApplicationFactory<HostApiMarker> factory,
        string sessionCookie
    )
    {
        var options = factory
            .Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(InteractiveAuthenticationDefaults.CookieSchemeName);
        var ticket = options.TicketDataFormat.Unprotect(sessionCookie);
        Assert.NotNull(ticket);
        return ticket.Principal;
    }

    private static void AssertSignedIn(HttpResponseMessage response)
    {
        var location = ReadLocation(response);
        Assert.Equal(ReturnUrl, location.PathAndQuery);
        Assert.NotNull(InteractiveLogin.ReadCookie(response, InteractiveLogin.SessionCookieName));
    }

    private static void AssertReturnedToLogin(HttpResponseMessage response, string error)
    {
        var location = ReadLocation(response);
        Assert.Equal(LoginPath, location.AbsolutePath);
        Assert.Equal(error, HttpUtility.ParseQueryString(location.Query)["error"]);
        Assert.Null(InteractiveLogin.ReadCookie(response, InteractiveLogin.SessionCookieName));
    }

    private static async ValueTask AssertSignInExpiredAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken
    )
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.Contains("data-error-code=\"sign_in_expired\"", body);
        Assert.Null(InteractiveLogin.ReadCookie(response, InteractiveLogin.SessionCookieName));
    }

    #endregion

    #region Start Tests

    [Fact]
    public async Task Start_WhenTheConnectionIsAllowed_RedirectsToTheProviderAndBindsTheBrowser()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);

        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        Assert.Equal(43, state.Length);
        Assert.Equal(43, browserSecret.Length);
    }

    [Fact]
    public async Task Start_WhenTheConnectionIsDisabled_ReturnsToTheLoginPageWithConnectionUnavailable()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(
            factory,
            tenantSettings: null,
            ["local", ConnectionName],
            isEnabled: false,
            TestRedirectConnectionStrategy.StrategyName,
            CancellationToken.None
        );
        var client = CreateClient(factory);

        using var response = await PostStartAsync(client, ReturnUrl, CancellationToken.None);

        AssertReturnedToLogin(response, "connection_unavailable");
        Assert.Null(InteractiveLogin.ReadCookie(response, RedirectSignInCookieName));
    }

    [Fact]
    public async Task Start_WhenTheClientDoesNotListTheConnection_ReturnsToTheLoginPageWithConnectionUnavailable()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(
            factory,
            tenantSettings: null,
            ["local"],
            isEnabled: true,
            TestRedirectConnectionStrategy.StrategyName,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var returnUrl = await ParkAuthorizationRequestAsync(client, CancellationToken.None);

        using var response = await PostStartAsync(client, returnUrl, CancellationToken.None);

        AssertReturnedToLogin(response, "connection_unavailable");
        Assert.Null(InteractiveLogin.ReadCookie(response, RedirectSignInCookieName));
    }

    [Fact]
    public async Task Start_WithoutTheAntiforgeryToken_IsRefusedAndBeginsNoSignIn()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Post, StartPath);
        var fields = new Dictionary<string, string> { ["ReturnUrl"] = ReturnUrl };
        request.Content = new FormUrlEncodedContent(fields);

        using var response = await client.SendAsync(request, CancellationToken.None);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Null(InteractiveLogin.ReadCookie(response, RedirectSignInCookieName));
    }

    #endregion

    #region LoginPage Tests

    [Fact]
    public async Task LoginPage_WhenTheClientAllowsARedirectConnection_RendersItsButton()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var returnUrl = await ParkAuthorizationRequestAsync(client, CancellationToken.None);

        using var response = await client.GetAsync(
            $"{LoginPath}?ReturnUrl={Uri.EscapeDataString(returnUrl)}",
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.Contains($"id=\"connection-{ConnectionName}\"", body);
    }

    [Fact]
    public async Task LoginPage_WhenTheRequestNamesTheConnection_BeginsItsSignIn()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var returnUrl = await ParkAuthorizationRequestAsync(
            client,
            $"&connection={ConnectionName}",
            CancellationToken.None
        );

        using var response = await client.GetAsync(
            $"{LoginPath}?ReturnUrl={Uri.EscapeDataString(returnUrl)}",
            CancellationToken.None
        );

        var location = ReadLocation(response);
        Assert.Equal(
            TestRedirectConnectionStrategy.AuthorizeEndpoint,
            location.GetLeftPart(UriPartial.Path)
        );
        Assert.NotNull(InteractiveLogin.ReadCookie(response, RedirectSignInCookieName));
    }

    [Fact]
    public async Task LoginPage_WhenTheRequestNamesItWithAcrValues_BeginsItsSignIn()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var returnUrl = await ParkAuthorizationRequestAsync(
            client,
            $"&acr_values={Uri.EscapeDataString("idp:" + ConnectionName)}",
            CancellationToken.None
        );

        using var response = await client.GetAsync(
            $"{LoginPath}?ReturnUrl={Uri.EscapeDataString(returnUrl)}",
            CancellationToken.None
        );

        var location = ReadLocation(response);
        Assert.Equal(
            TestRedirectConnectionStrategy.AuthorizeEndpoint,
            location.GetLeftPart(UriPartial.Path)
        );
        Assert.NotNull(InteractiveLogin.ReadCookie(response, RedirectSignInCookieName));
    }

    #endregion

    #region Callback Tests

    [Fact]
    public async Task Callback_WhenTheTransactionMatches_SignsTheUserInAndReturns()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        AssertSignedIn(response);
    }

    [Fact]
    public async Task Callback_WhenSignedIn_KeepsOnlyTheServersConnectionClaim()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        var connectionId = await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        AssertSignedIn(response);
        var sessionCookie = InteractiveLogin.ReadCookie(
            response,
            InteractiveLogin.SessionCookieName
        );
        Assert.NotNull(sessionCookie);
        var principal = ReadSessionPrincipal(factory, sessionCookie);
        var connectionClaim = Assert.Single(principal.FindAll(ConnectionClaimTypes.Connection));
        Assert.Equal(connectionId, connectionClaim.Value);
        Assert.Equal(
            TestRedirectConnectionStrategy.UpstreamName,
            principal.FindFirst("name")?.Value
        );
    }

    [Fact]
    public async Task Callback_WhenReplayed_IsRefusedWithSignInExpired()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);
        using var first = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );
        AssertSignedIn(first);

        using var replayed = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        await AssertSignInExpiredAsync(replayed, CancellationToken.None);
        var records = factory.Logs.GetSnapshot();
        // Event 41004 is RedirectSignInCallbackUnexplained.
        var record = Assert.Single(records, candidate => candidate.Id.Id == 41004);
        Assert.Contains(": no_transaction.", record.Message);
    }

    [Fact]
    public async Task Callback_WhenTheTransactionHasExpired_IsRefusedWithSignInExpired()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        factory.Clock.Advance(TimeSpan.FromMinutes(16));
        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        await AssertSignInExpiredAsync(response, CancellationToken.None);
    }

    [Fact]
    public async Task Callback_WhenAnotherBrowserBringsIt_IsRefusedAndSpendsTheTransaction()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);
        var (_, otherSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);
        Assert.NotEqual(browserSecret, otherSecret);

        using var foreign = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            otherSecret,
            CancellationToken.None
        );
        using var own = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        await AssertSignInExpiredAsync(foreign, CancellationToken.None);
        await AssertSignInExpiredAsync(own, CancellationToken.None);
    }

    [Fact]
    public async Task Callback_WhenNoTransactionExplainsIt_IsRefusedWithSignInExpired()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (_, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery("a-state-no-start-minted"),
            browserSecret,
            CancellationToken.None
        );

        await AssertSignInExpiredAsync(response, CancellationToken.None);
    }

    [Fact]
    public async Task Callback_WhenTheBrowserBringsNoCookie_IsRefusedWithSignInExpired()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, _) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret: null,
            CancellationToken.None
        );

        await AssertSignInExpiredAsync(response, CancellationToken.None);
    }

    [Fact]
    public async Task Callback_WhenTheProviderAnswersAnError_ReturnsToTheLoginPageWithConnectionFailed()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            $"?state={Uri.EscapeDataString(state)}&error=access_denied",
            browserSecret,
            CancellationToken.None
        );

        AssertReturnedToLogin(response, "connection_failed");
    }

    [Fact]
    public async Task Callback_WhenTheStrategyThrows_ReturnsToTheLoginPageWithConnectionFailed()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            $"?state={Uri.EscapeDataString(state)}&sub={TestRedirectConnectionStrategy.ThrowingSubject}",
            browserSecret,
            CancellationToken.None
        );

        AssertReturnedToLogin(response, "connection_failed");
        var records = factory.Logs.GetSnapshot();
        // Event 41008 is RedirectSignInCompleteFailed.
        var record = Assert.Single(records, candidate => candidate.Id.Id == 41008);
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.IsType<InvalidOperationException>(record.Exception);
        Assert.DoesNotContain(records, candidate => candidate.Id.Id == 41003);
    }

    [Fact]
    public async Task Callback_WhenTheConnectionIsDisabled_ReturnsToTheLoginPageWithConnectionUnavailable()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        var connectionId = await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);
        await DisableConnectionAsync(factory, connectionId, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        AssertReturnedToLogin(response, "connection_unavailable");
    }

    [Fact]
    public async Task Callback_WhenTheConnectionIsDisabled_LogsTheConnectionUnavailable()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        var connectionId = await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);
        await DisableConnectionAsync(factory, connectionId, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        AssertReturnedToLogin(response, "connection_unavailable");
        var records = factory.Logs.GetSnapshot();
        // Event 41005 is RedirectSignInConnectionUnavailable.
        var record = Assert.Single(records, candidate => candidate.Id.Id == 41005);
        Assert.Equal(LogLevel.Warning, record.Level);
    }

    [Fact]
    public async Task Callback_WhenTheConnectionWasRecreatedUnderTheSameName_ReturnsToTheLoginPageWithConnectionUnavailable()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        var connectionId = await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);
        await ReplaceConnectionAsync(factory, connectionId, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        AssertReturnedToLogin(response, "connection_unavailable");
        var records = factory.Logs.GetSnapshot();
        // Event 41005 is RedirectSignInConnectionUnavailable.
        var record = Assert.Single(records, candidate => candidate.Id.Id == 41005);
        Assert.Equal(LogLevel.Warning, record.Level);
    }

    [Fact]
    public async Task Callback_WhenTheClientDoesNotListTheConnection_ReturnsToTheLoginPageWithConnectionUnavailable()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var returnUrl = await ParkAuthorizationRequestAsync(client, CancellationToken.None);
        var (state, browserSecret) = await StartAsync(client, returnUrl, CancellationToken.None);
        // The client's list changes between the start and the callback.
        await AllowConnectionsAsync(factory, ["local"], CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        AssertReturnedToLogin(response, "connection_unavailable");
    }

    [Fact]
    public async Task Callback_WhenEmailMfaIsRequiredAndAChallengeReachesTheIdentity_HoldsTheSignInBehindARefreshingPage()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(
            factory,
            new Dictionary<string, object> { [OpenIdSettingNames.EmailMfaRequired] = true },
            ["local", ConnectionName],
            isEnabled: true,
            TestRedirectConnectionStrategy.StrategyName,
            CancellationToken.None
        );
        await using var host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(serviceCollection =>
                serviceCollection.AddSingleton<IInteractiveSecondFactor>(new ReachingSecondFactor())
            )
        );
        var client = CreateClient(host);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.Contains($"<meta http-equiv=\"refresh\" content=\"0;url={LoginCodePath}", body);
        Assert.Contains($"<a id=\"redirect-sign-in-continue\" href=\"{LoginCodePath}", body);
        Assert.Null(InteractiveLogin.ReadCookie(response, InteractiveLogin.SessionCookieName));
        var pendingCookie = InteractiveLogin.ReadCookie(response, PendingCookieName);
        Assert.NotNull(pendingCookie);

        using var codeResponse = await PostCodeAsync(
            client,
            pendingCookie,
            TestResponse,
            CancellationToken.None
        );

        AssertSignedIn(codeResponse);
    }

    [Fact]
    public async Task Callback_WhenAFactorIsRequiredAndAnEnrollerCanEnroll_HoldsTheSignInBehindARefreshingPage()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(
            factory,
            new Dictionary<string, object> { [OpenIdSettingNames.MfaRequired] = true },
            ["local", ConnectionName],
            isEnabled: true,
            TestRedirectConnectionStrategy.StrategyName,
            CancellationToken.None
        );
        await using var host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(serviceCollection =>
            {
                serviceCollection.AddSingleton<IInteractiveSecondFactor>(
                    new ReachingSecondFactor(EnrollKind, isStandalone: true)
                );
                serviceCollection.AddSingleton<IInteractiveSecondFactorEnroller>(
                    new EnrollingEnroller()
                );
            })
        );
        var client = CreateClient(host);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.Contains($"<meta http-equiv=\"refresh\" content=\"0;url={LoginEnrollPath}", body);
        Assert.Contains($"<a id=\"redirect-sign-in-continue\" href=\"{LoginEnrollPath}", body);
        Assert.Null(InteractiveLogin.ReadCookie(response, InteractiveLogin.SessionCookieName));
        Assert.NotNull(InteractiveLogin.ReadCookie(response, PendingCookieName));
    }

    [Theory]
    [InlineData(OpenIdSettingNames.MfaRequired)]
    [InlineData(OpenIdSettingNames.EmailMfaRequired)]
    public async Task Callback_WhenASecondFactorIsRequiredThatNoChallengeReaches_IsRefusedWithAccessDenied(
        string settingName
    )
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(
            factory,
            new Dictionary<string, object> { [settingName] = true },
            ["local", ConnectionName],
            isEnabled: true,
            TestRedirectConnectionStrategy.StrategyName,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        AssertReturnedToLogin(response, "access_denied");
        Assert.Null(InteractiveLogin.ReadCookie(response, PendingCookieName));
    }

    [Fact]
    public async Task Callback_WhenAParameterIsRepeated_IsRefusedWithConnectionFailed()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);
        var query = CreateCallbackQuery(state) + "&sub=other";

        using var response = await GetCallbackAsync(
            client,
            query,
            browserSecret,
            CancellationToken.None
        );

        AssertReturnedToLogin(response, "connection_failed");
    }

    #endregion

    #region PostCallback Tests

    [Fact]
    public async Task PostCallback_WhenTheBrowserSendsNoCookie_PostsItselfOnceAndSignsIn()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);
        var fields = new Dictionary<string, string> { ["state"] = state, ["sub"] = Subject };

        using var page = await PostCallbackAsync(
            client,
            fields,
            browserSecret: null,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var body = await page.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.Contains(
            $"<form id=\"redirect-sign-in-continue\" method=\"post\" action=\"{CallbackPath}\">",
            body
        );
        Assert.Contains($"<input type=\"hidden\" name=\"state\" value=\"{state}\" />", body);
        Assert.Contains($"<input type=\"hidden\" name=\"{ReplayFieldName}\" value=\"1\" />", body);

        var reposted = new Dictionary<string, string>(fields) { [ReplayFieldName] = "1" };
        using var response = await PostCallbackAsync(
            client,
            reposted,
            browserSecret,
            CancellationToken.None
        );

        AssertSignedIn(response);
    }

    [Fact]
    public async Task PostCallback_WhenTheSelfPostStillCarriesNoCookie_IsRefusedWithSignInExpired()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (state, _) = await StartAsync(client, ReturnUrl, CancellationToken.None);
        var reposted = new Dictionary<string, string>
        {
            ["state"] = state,
            ["sub"] = Subject,
            [ReplayFieldName] = "1",
        };

        using var response = await PostCallbackAsync(
            client,
            reposted,
            browserSecret: null,
            CancellationToken.None
        );

        await AssertSignInExpiredAsync(response, CancellationToken.None);
    }

    [Fact]
    public async Task PostCallback_WhenTheConnectionAcceptsNoFormPost_IsRefusedWithMethodNotAllowed()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(
            factory,
            tenantSettings: null,
            ["local", ConnectionName],
            isEnabled: true,
            TestRedirectConnectionStrategy.GetOnlyStrategyName,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var (state, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);
        var fields = new Dictionary<string, string> { ["state"] = state, ["sub"] = Subject };

        using var refused = await PostCallbackAsync(
            client,
            fields,
            browserSecret,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.MethodNotAllowed, refused.StatusCode);
        Assert.Null(InteractiveLogin.ReadCookie(refused, InteractiveLogin.SessionCookieName));

        using var response = await GetCallbackAsync(
            client,
            CreateCallbackQuery(state),
            browserSecret,
            CancellationToken.None
        );

        AssertSignedIn(response);
    }

    [Fact]
    public async Task PostCallback_WhenTheBodyIsNotAForm_IsRefusedWithSignInExpired()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (_, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        using var request = new HttpRequestMessage(HttpMethod.Post, CallbackPath);
        request.Headers.Add("Cookie", $"{RedirectSignInCookieName}={browserSecret}");
        request.Content = new StringContent("{}", SecureEncoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, CancellationToken.None);

        await AssertSignInExpiredAsync(response, CancellationToken.None);
    }

    [Fact]
    public async Task PostCallback_WhenTheFormBodyIsMalformed_IsRefusedWithSignInExpired()
    {
        await using var factory = new RedirectConnectionApplicationFactory();
        await SeedAsync(factory, CancellationToken.None);
        var client = CreateClient(factory);
        var (_, browserSecret) = await StartAsync(client, ReturnUrl, CancellationToken.None);

        // A multipart section whose closing boundary never comes.
        using var request = new HttpRequestMessage(HttpMethod.Post, CallbackPath);
        request.Headers.Add("Cookie", $"{RedirectSignInCookieName}={browserSecret}");
        request.Content = new StringContent(
            "--b\r\nContent-Disposition: form-data; name=\"code\"\r\n\r\nx",
            SecureEncoding.UTF8
        );
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(
            "multipart/form-data; boundary=b"
        );
        using var response = await client.SendAsync(request, CancellationToken.None);

        await AssertSignInExpiredAsync(response, CancellationToken.None);
    }

    #endregion
}
