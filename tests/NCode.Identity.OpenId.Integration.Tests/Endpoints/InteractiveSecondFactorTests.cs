// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Host;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// A second-factor kind that a consumer registers takes part in the sign-in like the built-in kinds: its methods reach
// the session and the multi-factor authentication context (ADR-1566).
public class InteractiveSecondFactorTests
{
    private const string UserName = "factor-user";
    private const string Password = "factor-user-password-1";
    private const string ClientId = "it-second-factor-public";
    private const string RedirectUri = "https://client.example/callback";
    private const string ReturnUrl = "/foo";
    private const string LoginPath = "/account/login";
    private const string LoginCodePath = "/account/login/code";
    private const string LoginSecondFactorPath = "/account/login/second-factor";
    private const string PendingCookieName = "__Host-NCode.Identity.Interactive.PendingSignIn";
    private const string AntiforgeryRequestCookieName = "__Host-XSRF-TOKEN";
    private const string AntiforgeryFieldName = "__RequestVerificationToken";
    private const string AntiforgeryCookiePrefix = "__Host-NCode.Identity.Antiforgery";
    private const string TestKind = "test";
    private const string TestResponse = "424242";

    #region Scaffolding

    private sealed class TestSecondFactor : IInteractiveSecondFactor
    {
        private int _beginCount;

        public int BeginCount => Volatile.Read(ref _beginCount);

        public string Kind => TestKind;

        public int Order => 1;

        public bool RequiresScript => false;

        public bool IsStandalone => true;

        public bool RaisesAuthenticationContext => true;

        public IReadOnlyList<string> AuthenticationMethods { get; } = ["otp", "mfa"];

        public ValueTask<string?> GetScriptOptionsOrDefaultAsync(
            OpenIdContext openIdContext,
            ResolvedConnection connection,
            ClaimsPrincipal principal,
            string flowId,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult<string?>(null);

        public bool IsEnabled(ResolvedConnection connection) => true;

        public string GetDisplayName(InteractiveLocale locale) => "Test factor";

        public ValueTask<InteractiveSecondFactorState> GetStateAsync(
            OpenIdContext openIdContext,
            ResolvedConnection connection,
            ClaimsPrincipal principal,
            CancellationToken cancellationToken
        ) =>
            ValueTask.FromResult(
                InteractiveSecondFactorState.Create(holdsCredential: true, canComplete: true)
            );

        public ValueTask<InteractiveSecondFactorBeginResult> BeginAsync(
            OpenIdContext openIdContext,
            ResolvedConnection connection,
            ClaimsPrincipal principal,
            InteractiveLocale locale,
            CancellationToken cancellationToken
        )
        {
            Interlocked.Increment(ref _beginCount);
            return ValueTask.FromResult(
                InteractiveSecondFactorBeginResult.Accepted("test-flow", isDelivered: false)
            );
        }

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
                    ? InteractiveSecondFactorCompleteResult.Accepted(["otp", "mfa"])
                    : InteractiveSecondFactorCompleteResult.Refused("invalid_code")
            );
        }
    }

    private static Action<IWebHostBuilder> UseTestFactor() =>
        builder =>
            builder.ConfigureTestServices(serviceCollection =>
                serviceCollection.AddSingleton<IInteractiveSecondFactor, TestSecondFactor>()
            );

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

    private static string? ReadCookie(HttpResponseMessage response, string name) =>
        ReadCookies(response)
            .Where(cookie => string.Equals(cookie.Name, name, StringComparison.Ordinal))
            .Select(cookie => cookie.Value)
            .FirstOrDefault(value => value.Length > 0);

    // Posts the password form, and returns where it redirects with the pending sign-in cookie it sets.
    private static async ValueTask<(Uri Location, string? PendingCookie)> SubmitPasswordAsync(
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        using var response = await InteractiveLogin.SubmitLoginAsync(
            client,
            UserName,
            Password,
            ReturnUrl,
            cancellationToken
        );
        return (ReadLocation(response), ReadCookie(response, PendingCookieName));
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

    private static async ValueTask<JsonElement> ReadIdTokenPayloadAsync(
        HttpClient client,
        string sessionCookie,
        CancellationToken cancellationToken
    )
    {
        var query =
            $"?client_id={Uri.EscapeDataString(ClientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}"
            + "&response_type=code&scope=openid&state=abc123&prompt=none"
            + TestPkce.QueryParameters;
        using var authorize = new HttpRequestMessage(HttpMethod.Get, "/oauth2/authorize" + query);
        authorize.Headers.Add("Cookie", $"{InteractiveLogin.SessionCookieName}={sessionCookie}");
        using var authorizeResponse = await client.SendAsync(authorize, cancellationToken);
        Assert.NotNull(authorizeResponse.Headers.Location);
        var parameters = HttpUtility.ParseQueryString(authorizeResponse.Headers.Location.Query);
        var code = parameters["code"];
        Assert.True(!string.IsNullOrEmpty(code), $"error='{parameters["error"]}'");

        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "/oauth2/token");
        tokenRequest.Content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = ClientId,
                ["code_verifier"] = TestPkce.CodeVerifier,
            }
        );
        using var tokenResponse = await client.SendAsync(tokenRequest, cancellationToken);
        var tokenBody = await tokenResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(tokenResponse.StatusCode == HttpStatusCode.OK, tokenBody);

        var tokens = JsonElement.Parse(tokenBody);
        var idToken = tokens.GetProperty("id_token").GetString();
        Assert.NotNull(idToken);
        var payloadSegment = idToken.Split('.')[1];
        var payload = BinaryTextEncoding.DecodeToArray(
            payloadSegment,
            BinaryTextFormat.Base64UrlStrict
        );
        return JsonElement.Parse(payload);
    }

    #endregion

    #region Sign-in Tests

    [Fact]
    public async Task SignIn_TestFactor_SessionCarriesItsMethodsAndTheMultiFactorAcr()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await using var host = factory.WithWebHostBuilder(UseTestFactor());
        var client = CreateClient(host);

        var (location, pendingCookie) = await SubmitPasswordAsync(client, CancellationToken.None);

        Assert.Equal(LoginCodePath, location.AbsolutePath);
        Assert.NotNull(pendingCookie);
        using var pageRequest = new HttpRequestMessage(HttpMethod.Get, LoginCodePath);
        pageRequest.Headers.Add("Cookie", $"{PendingCookieName}={pendingCookie}");
        using var pageResponse = await client.SendAsync(pageRequest, CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, pageResponse.StatusCode);
        var body = await pageResponse.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.Contains("id=\"verify\"", body);
        Assert.DoesNotContain("id=\"resend\"", body);

        using var codeResponse = await PostCodeAsync(
            client,
            pendingCookie,
            TestResponse,
            CancellationToken.None
        );
        var signedInLocation = ReadLocation(codeResponse);
        Assert.Equal(ReturnUrl, signedInLocation.AbsolutePath);
        var sessionCookie = ReadCookie(codeResponse, InteractiveLogin.SessionCookieName);
        Assert.NotNull(sessionCookie);

        var payload = await ReadIdTokenPayloadAsync(client, sessionCookie, CancellationToken.None);

        var amr = payload.GetProperty("amr").EnumerateArray().Select(item => item.GetString());
        Assert.Contains("pwd", amr);
        Assert.Contains("otp", amr);
        Assert.Contains("mfa", amr);
        using var scope = factory.CreateTenantScope();
        var resolver =
            scope.ServiceProvider.GetRequiredService<IAuthenticationContextReferenceResolver>();
        var settingsFactory = scope.ServiceProvider.GetRequiredService<ISettingCollectionFactory>();
        var request = new AuthenticationContextReferenceRequest
        {
            AuthenticationMethods = ["pwd", "otp", "mfa"],
            Settings = settingsFactory.Create(),
        };
        var expectedAcr = await resolver.ResolveAsync(request, CancellationToken.None);
        Assert.NotNull(expectedAcr);
        Assert.Equal(expectedAcr, payload.GetProperty("acr").GetString());
    }

    [Fact]
    public async Task SignIn_MfaRequiredAndNoKindEnabled_IsRefusedWithAccessDenied()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedTenantSettingsAsync(
            new Dictionary<string, object>
            {
                [OpenIdSettingNames.MfaRequired] = true,
                [OpenIdSettingNames.TotpEnabled] = false,
                [OpenIdSettingNames.PasskeyEnabled] = false,
            },
            CancellationToken.None
        );
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);

        var (location, pendingCookie) = await SubmitPasswordAsync(client, CancellationToken.None);

        Assert.Equal(LoginPath, location.AbsolutePath);
        Assert.Equal("access_denied", HttpUtility.ParseQueryString(location.Query)["error"]);
        Assert.Null(pendingCookie);
    }

    [Fact]
    public async Task PostSecondFactorChooser_WithoutTheAntiforgeryToken_IsRefusedAndBeginsNothing()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        await using var host = factory.WithWebHostBuilder(UseTestFactor());
        var client = CreateClient(host);
        var (_, pendingCookie) = await SubmitPasswordAsync(client, CancellationToken.None);
        Assert.NotNull(pendingCookie);
        var factors = host.Services.GetServices<IInteractiveSecondFactor>();
        var testFactor = factors.OfType<TestSecondFactor>().Single();
        var beganBefore = testFactor.BeginCount;
        using var request = new HttpRequestMessage(HttpMethod.Post, LoginSecondFactorPath);
        request.Headers.Add("Cookie", $"{PendingCookieName}={pendingCookie}");
        request.Content = new FormUrlEncodedContent(
            new Dictionary<string, string> { ["kind"] = TestKind }
        );

        using var response = await client.SendAsync(request, CancellationToken.None);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(beganBefore, testFactor.BeginCount);
    }

    #endregion

    #region Password Grant Tests

    [Fact]
    public async Task PasswordGrant_MfaRequired_IsRefused()
    {
        const string clientSecret = "second-factor-client-secret";
        await using var factory = new HostApplicationFactory();
        await factory.SeedTenantSettingsAsync(
            new Dictionary<string, object> { [OpenIdSettingNames.MfaRequired] = true },
            CancellationToken.None
        );
        await factory.SeedConfidentialClientAsync(
            "it-second-factor-confidential",
            clientSecret,
            [OpenIdProtocol.GrantTypes.Password],
            CancellationToken.None
        );
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        using var content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.Password,
                ["client_id"] = "it-second-factor-confidential",
                ["client_secret"] = clientSecret,
                ["username"] = UserName,
                ["password"] = Password,
                ["scope"] = OpenIdProtocol.ScopeTypes.OpenId,
            }
        );

        using var response = await client.PostAsync(
            "/oauth2/token",
            content,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.Equal("invalid_grant", JsonElement.Parse(body).GetProperty("error").GetString());
    }

    #endregion
}
