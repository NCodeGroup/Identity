// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Buffers;
using NCode.Identity.Events;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Host;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.WebAuthn.TestSupport;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// An end user whose sign-in requires a second factor and who holds none enrolls an authenticator app or a passkey
// during the sign-in, which then completes it, and the pending sign-in opens nothing else (ADR-1566 decision 8).
public partial class InteractiveSignInEnrollmentTests
{
    private const string UserName = "enroll-user";
    private const string Password = "enroll-user-password-1";
    private const string Origin = "http://localhost";
    private const string ClientId = "it-enroll-public";
    private const string RedirectUri = "https://client.example/callback";
    private const string ReturnUrl = "/foo";
    private const string LoginPath = "/account/login";
    private const string LoginCodePath = "/account/login/code";
    private const string EnrollPath = "/account/login/enroll";
    private const string EnrollSetupPath = "/account/login/enroll/setup";
    private const string SecurityPath = "/account/security";
    private const string MultiFactorAcr =
        "http://schemas.openid.net/pape/policies/2007/06/multi-factor";
    private const string PendingCookieName = "__Host-NCode.Identity.Interactive.PendingSignIn";

    #region Scaffolding

    private static Action<IWebHostBuilder> UseRecorder(RecordingAuditEventHandler recorder) =>
        builder =>
            builder.ConfigureTestServices(serviceCollection =>
                serviceCollection.AddSingleton<IEventHandler<IAuditEvent>>(recorder)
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

    // Reads the raw value of the cookie of exactly this name, or null when the response sets none or clears it.
    private static string? ReadCookie(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies
                .Select(cookie => cookie.Split(';')[0].Split('=', 2))
                .Where(pair => pair[0] == name && pair[1].Length > 0)
                .Select(pair => pair[1])
                .FirstOrDefault()
            : null;

    // Computes the code of RFC 6238 on its own from the key the page shows, as an authenticator app does.
    [SuppressMessage(
        "Security",
        "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "RFC 6238 computes a code with HMAC-SHA-1, which every authenticator app supports."
    )]
    private static string ComputeCode(TimeProvider clock, string setupKey, int stepOffset)
    {
        var base32 = setupKey.Replace(" ", string.Empty, StringComparison.Ordinal);
        var secret = BinaryTextEncoding.DecodeToArray(base32, BinaryTextFormat.Base32);
        var step = clock.GetUtcNow().ToUnixTimeSeconds() / 30 + stepOffset;
        var counter = BitConverter.GetBytes(step);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(counter);

        var hash = HMACSHA1.HashData(secret, counter);
        var offset = hash[^1] & 0x0F;
        var number =
            (hash[offset] & 0x7F) << 24
            | hash[offset + 1] << 16
            | hash[offset + 2] << 8
            | hash[offset + 3];
        return (number % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    [GeneratedRegex("<code id=\"setup-key\">([A-Z2-7 ]+)</code>")]
    private static partial Regex SetupKeyRegex();

    [GeneratedRegex("data-webauthn-options=\"([^\"]*)\"")]
    private static partial Regex OptionsRegex();

    private static async ValueTask<string> GetPendingPageAsync(
        HttpClient client,
        string url,
        string pendingCookie,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", $"{PendingCookieName}={pendingCookie}");
        using var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        return body;
    }

    private static async ValueTask<HttpResponseMessage> PostPendingAsync(
        HttpClient client,
        string pageUrl,
        string path,
        string pendingCookie,
        IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken
    ) =>
        await InteractiveLogin.PostFormAsync(
            client,
            pageUrl,
            path,
            sessionCookie: null,
            fields,
            new Dictionary<string, string> { ["Cookie"] = $"{PendingCookieName}={pendingCookie}" },
            cancellationToken
        );

    // Posts the password form of an account that holds no factor while a second factor is required, and returns the
    // response.
    private static ValueTask<HttpResponseMessage> SubmitPasswordAsync(
        HttpClient client,
        CancellationToken cancellationToken
    ) =>
        InteractiveLogin.SubmitLoginAsync(client, UserName, Password, ReturnUrl, cancellationToken);

    // Posts the password form and returns the pending sign-in cookie of the enrollment it redirects to.
    private static async ValueTask<string> BeginSignInAsync(
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        using var response = await SubmitPasswordAsync(client, cancellationToken);
        Assert.Equal(EnrollPath, ReadLocation(response).AbsolutePath);
        Assert.Null(ReadCookie(response, InteractiveLogin.SessionCookieName));
        var pending = ReadCookie(response, PendingCookieName);
        Assert.NotNull(pending);
        return pending;
    }

    // Chooses the kind on the chooser and returns the address of its setup page.
    private static async ValueTask<Uri> ChooseKindAsync(
        HttpClient client,
        string pendingCookie,
        string kind,
        CancellationToken cancellationToken
    )
    {
        using var response = await PostPendingAsync(
            client,
            EnrollPath,
            EnrollPath,
            pendingCookie,
            new Dictionary<string, string> { ["kind"] = kind },
            cancellationToken
        );
        var location = ReadLocation(response);
        Assert.Equal(EnrollSetupPath, location.AbsolutePath);
        return location;
    }

    // Posts the code of the setup page and returns the response.
    private static ValueTask<HttpResponseMessage> PostSetupAsync(
        HttpClient client,
        string pendingCookie,
        Uri setupLocation,
        string kind,
        string code,
        CancellationToken cancellationToken
    )
    {
        var flow = HttpUtility.ParseQueryString(setupLocation.Query)["flow"];
        Assert.NotNull(flow);
        return PostPendingAsync(
            client,
            setupLocation.PathAndQuery,
            EnrollSetupPath,
            pendingCookie,
            new Dictionary<string, string>
            {
                ["kind"] = kind,
                ["flow"] = flow,
                ["code"] = code,
                ["name"] = "My authenticator",
            },
            cancellationToken
        );
    }

    // Enrolls an authenticator app during the sign-in with the code of the previous time step, so the code of the
    // current one still completes a later sign-in, and returns the response that creates the session and the key.
    private static async ValueTask<(HttpResponseMessage Response, string SetupKey)> EnrollTotpAsync(
        HttpClient client,
        TimeProvider clock,
        CancellationToken cancellationToken
    )
    {
        var pendingCookie = await BeginSignInAsync(client, cancellationToken);
        var chooser = await GetPendingPageAsync(
            client,
            EnrollPath,
            pendingCookie,
            cancellationToken
        );
        Assert.Contains("totp", chooser, StringComparison.Ordinal);
        var setupLocation = await ChooseKindAsync(client, pendingCookie, "totp", cancellationToken);
        var page = await GetPendingPageAsync(
            client,
            setupLocation.PathAndQuery,
            pendingCookie,
            cancellationToken
        );
        var match = SetupKeyRegex().Match(page);
        Assert.True(match.Success, page);
        var setupKey = match.Groups[1].Value;
        var response = await PostSetupAsync(
            client,
            pendingCookie,
            setupLocation,
            "totp",
            ComputeCode(clock, setupKey, stepOffset: -1),
            cancellationToken
        );
        return (response, setupKey);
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
        var payload = BinaryTextEncoding.DecodeToArray(
            idToken.Split('.')[1],
            BinaryTextFormat.Base64UrlStrict
        );
        return JsonElement.Parse(payload);
    }

    private static List<string?> ReadAmr(JsonElement payload) =>
        payload.GetProperty("amr").EnumerateArray().Select(item => item.GetString()).ToList();

    private static Dictionary<string, object> MfaRequiredSettings() =>
        new() { [OpenIdSettingNames.MfaRequired] = true };

    // A host whose clock stands still, so a code is judged in the time step it was computed in.
    private sealed class StandingClockApplicationFactory : HostApplicationFactory
    {
        public ShiftedTimeProvider Clock { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(serviceCollection =>
                serviceCollection.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock))
            );
        }
    }

    #endregion

    #region Tests

    [Fact]
    public async Task SignIn_RequiredFactorAndNone_EnrollsAnAuthenticatorAndCreatesTheSession()
    {
        var recorder = new RecordingAuditEventHandler();
        await using var factory = new StandingClockApplicationFactory();
        await factory.SeedTenantSettingsAsync(MfaRequiredSettings(), CancellationToken.None);
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        await using var host = factory.WithWebHostBuilder(UseRecorder(recorder));
        var client = CreateClient(host);

        var (response, _) = await EnrollTotpAsync(client, factory.Clock, CancellationToken.None);
        using var signedIn = response;

        Assert.Equal(ReturnUrl, ReadLocation(response).AbsolutePath);
        var sessionCookie = ReadCookie(response, InteractiveLogin.SessionCookieName);
        Assert.NotNull(sessionCookie);
        var payload = await ReadIdTokenPayloadAsync(client, sessionCookie, CancellationToken.None);
        var amr = ReadAmr(payload);
        Assert.Contains("pwd", amr);
        Assert.Contains("otp", amr);
        Assert.Contains("mfa", amr);
        Assert.Equal(MultiFactorAcr, payload.GetProperty("acr").GetString());
        var names = recorder.Events.Select(candidate => candidate.EventName).ToList();
        var enrollment = names.IndexOf("second_factor.enrollment");
        var verified = names.IndexOf("subject.second_factor");
        Assert.True(enrollment >= 0, string.Join(", ", names));
        Assert.True(verified > enrollment, string.Join(", ", names));
        var audited = JsonSerializer.Serialize<object>(recorder.Events.ElementAt(verified));
        Assert.Contains("totp", audited, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SignIn_RequiredFactorAndNone_EnrollsAPasskey()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        await using var factory = new HostApplicationFactory();
        await factory.SeedTenantSettingsAsync(MfaRequiredSettings(), CancellationToken.None);
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var pendingCookie = await BeginSignInAsync(client, CancellationToken.None);
        var setupLocation = await ChooseKindAsync(
            client,
            pendingCookie,
            "passkey",
            CancellationToken.None
        );
        var page = await GetPendingPageAsync(
            client,
            setupLocation.PathAndQuery,
            pendingCookie,
            CancellationToken.None
        );
        var match = OptionsRegex().Match(page);
        Assert.True(match.Success, page);
        var options = HttpUtility.HtmlDecode(match.Groups[1].Value);

        using var response = await PostSetupAsync(
            client,
            pendingCookie,
            setupLocation,
            "passkey",
            authenticator.CreateRegistrationResponse(options, Origin),
            CancellationToken.None
        );

        Assert.Equal(ReturnUrl, ReadLocation(response).AbsolutePath);
        var sessionCookie = ReadCookie(response, InteractiveLogin.SessionCookieName);
        Assert.NotNull(sessionCookie);
        var payload = await ReadIdTokenPayloadAsync(client, sessionCookie, CancellationToken.None);
        Assert.Contains("pop", ReadAmr(payload));
    }

    [Fact]
    public async Task SignIn_AccountHoldsAFactor_IsNeverSentToTheEnrollment()
    {
        await using var factory = new StandingClockApplicationFactory();
        await factory.SeedTenantSettingsAsync(MfaRequiredSettings(), CancellationToken.None);
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var (enrolled, _) = await EnrollTotpAsync(client, factory.Clock, CancellationToken.None);
        enrolled.Dispose();

        using var response = await SubmitPasswordAsync(client, CancellationToken.None);

        Assert.Equal(LoginCodePath, ReadLocation(response).AbsolutePath);
        Assert.NotNull(ReadCookie(response, PendingCookieName));
    }

    [Fact]
    public async Task SignIn_NoEnabledKind_IsRefusedWithAccessDenied()
    {
        await using var factory = new HostApplicationFactory();
        var settings = MfaRequiredSettings();
        settings[OpenIdSettingNames.TotpEnabled] = false;
        settings[OpenIdSettingNames.PasskeyEnabled] = false;
        await factory.SeedTenantSettingsAsync(settings, CancellationToken.None);
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);

        using var response = await SubmitPasswordAsync(client, CancellationToken.None);

        var location = ReadLocation(response);
        Assert.NotEqual(EnrollPath, location.AbsolutePath);
        Assert.Equal("access_denied", HttpUtility.ParseQueryString(location.Query)["error"]);
        Assert.Null(ReadCookie(response, InteractiveLogin.SessionCookieName));
        Assert.Null(ReadCookie(response, PendingCookieName));
    }

    [Fact]
    public async Task SetupPage_Always_IsNeverStored()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedTenantSettingsAsync(MfaRequiredSettings(), CancellationToken.None);
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var pendingCookie = await BeginSignInAsync(client, CancellationToken.None);
        var setupLocation = await ChooseKindAsync(
            client,
            pendingCookie,
            "totp",
            CancellationToken.None
        );

        using var request = new HttpRequestMessage(HttpMethod.Get, setupLocation.PathAndQuery);
        request.Headers.Add("Cookie", $"{PendingCookieName}={pendingCookie}");
        using var response = await client.SendAsync(request, CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cacheControl = response.Headers.CacheControl;
        Assert.NotNull(cacheControl);
        Assert.True(cacheControl.NoStore);
    }

    [Theory]
    [InlineData(EnrollPath)]
    [InlineData(EnrollSetupPath)]
    public async Task PostEnrollment_WithoutTheAntiforgeryToken_IsRefusedAndBeginsNothing(
        string path
    )
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedTenantSettingsAsync(MfaRequiredSettings(), CancellationToken.None);
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var pendingCookie = await BeginSignInAsync(client, CancellationToken.None);
        var fields = new Dictionary<string, string>
        {
            ["kind"] = "totp",
            ["flow"] = "flow-1",
            ["code"] = "123456",
            ["name"] = "My authenticator",
        };
        using var content = new FormUrlEncodedContent(fields);
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("Cookie", $"{PendingCookieName}={pendingCookie}");
        request.Content = content;

        using var response = await client.SendAsync(request, CancellationToken.None);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var signIn = await SubmitPasswordAsync(client, CancellationToken.None);
        Assert.Equal(EnrollPath, ReadLocation(signIn).AbsolutePath);
    }

    [Fact]
    public async Task PendingCookie_OpensNoSecurityPage()
    {
        await using var factory = new HostApplicationFactory();
        await factory.SeedTenantSettingsAsync(MfaRequiredSettings(), CancellationToken.None);
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var pendingCookie = await BeginSignInAsync(client, CancellationToken.None);

        using var request = new HttpRequestMessage(HttpMethod.Get, SecurityPath);
        request.Headers.Add("Cookie", $"{PendingCookieName}={pendingCookie}");
        using var response = await client.SendAsync(request, CancellationToken.None);

        Assert.Equal(LoginPath, ReadLocation(response).AbsolutePath);
    }

    #endregion
}
