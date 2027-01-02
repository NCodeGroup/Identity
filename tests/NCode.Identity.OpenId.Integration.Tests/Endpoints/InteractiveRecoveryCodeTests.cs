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
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// A signed-in end user who holds an authenticator generates a set of recovery codes from the security page, sees them
// once, and signs in with one of them, which is spent (ADR-1566 and ADR-1567).
public partial class InteractiveRecoveryCodeTests
{
    private const string UserName = "recovery-user";
    private const string Password = "recovery-user-password-1";
    private const string ClientId = "it-recovery-public";
    private const string RedirectUri = "https://client.example/callback";
    private const string ReturnUrl = "/foo";
    private const string LoginPath = "/account/login";
    private const string LoginCodePath = "/account/login/code";
    private const string LoginSecondFactorPath = "/account/login/second-factor";
    private const string SecurityPath = "/account/security";
    private const string EnrollPath = "/account/security/enroll";
    private const string EnrollBeginPath = "/account/security/enroll/begin";
    private const string PendingCookieName = "__Host-NCode.Identity.Interactive.PendingSignIn";
    private const string RecoveryCodeKind = "recovery_code";
    private const int CodesPerSet = 10;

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

    private static async ValueTask<string> GetPageAsync(
        HttpClient client,
        string url,
        string sessionCookie,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", $"{InteractiveLogin.SessionCookieName}={sessionCookie}");
        using var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        Assert.True(response.Headers.CacheControl?.NoStore);
        return body;
    }

    private static async ValueTask<Uri> PostAsync(
        HttpClient client,
        string path,
        string sessionCookie,
        IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken
    )
    {
        using var response = await InteractiveLogin.PostFormAsync(
            client,
            LoginPath,
            path,
            sessionCookie,
            fields,
            cancellationToken
        );
        return ReadLocation(response);
    }

    private static ValueTask<string> SignInAsync(
        HttpClient client,
        CancellationToken cancellationToken
    ) => InteractiveLogin.SignInAsync(client, UserName, Password, cancellationToken);

    // Enrolls an authenticator app with the code of the previous time step, so the code of the current one still
    // completes a sign-in, and returns its key.
    private static async ValueTask<string> EnrollAuthenticatorAsync(
        HttpClient client,
        TimeProvider clock,
        string sessionCookie,
        CancellationToken cancellationToken
    )
    {
        var begun = await PostAsync(
            client,
            EnrollBeginPath,
            sessionCookie,
            new Dictionary<string, string> { ["kind"] = "totp" },
            cancellationToken
        );
        Assert.Equal(EnrollPath, begun.AbsolutePath);
        var page = await GetPageAsync(client, begun.PathAndQuery, sessionCookie, cancellationToken);
        var match = SetupKeyRegex().Match(page);
        Assert.True(match.Success, page);
        var setupKey = match.Groups[1].Value;
        var flow = HttpUtility.ParseQueryString(begun.Query)["flow"];
        Assert.NotNull(flow);

        var code = ComputeCode(clock, setupKey, stepOffset: -1);
        var enrolled = await PostAsync(
            client,
            EnrollPath,
            sessionCookie,
            new Dictionary<string, string>
            {
                ["kind"] = "totp",
                ["flow"] = flow,
                ["code"] = code,
                ["name"] = "My phone",
            },
            cancellationToken
        );
        Assert.Equal(SecurityPath + "?status=enrolled", enrolled.PathAndQuery);
        return setupKey;
    }

    [GeneratedRegex("<code id=\"setup-key\">([A-Z2-7 ]+)</code>")]
    private static partial Regex SetupKeyRegex();

    [GeneratedRegex("<li><code>([^<]+)</code></li>")]
    private static partial Regex RecoveryCodeRegex();

    // Seeds the account and enrolls an authenticator app in a session of its own, which it returns.
    private static async ValueTask<string> SeedAccountWithAuthenticatorAsync(
        StandingClockApplicationFactory factory,
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        await factory.SeedLocalAccountAsync(UserName, Password, cancellationToken);
        var sessionCookie = await SignInAsync(client, cancellationToken);
        await EnrollAuthenticatorAsync(client, factory.Clock, sessionCookie, cancellationToken);
        return sessionCookie;
    }

    // Generates a set of recovery codes in the session and returns the codes the page shows, once.
    private static async ValueTask<IReadOnlyList<string>> GenerateAsync(
        HttpClient client,
        string sessionCookie,
        CancellationToken cancellationToken
    )
    {
        using var response = await InteractiveLogin.PostFormAsync(
            client,
            LoginPath,
            EnrollBeginPath,
            sessionCookie,
            new Dictionary<string, string> { ["kind"] = RecoveryCodeKind },
            cancellationToken
        );
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Contains("id=\"recovery-codes\"", body, StringComparison.Ordinal);

        var matches = RecoveryCodeRegex().Matches(body);
        var codes = matches.Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(CodesPerSet, codes.Count);
        return codes;
    }

    // Posts the password form of the account and chooses the recovery codes, and returns the pending sign-in cookie.
    private static async ValueTask<string> ChooseRecoveryCodesAsync(
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        using var passwordResponse = await InteractiveLogin.SubmitLoginAsync(
            client,
            UserName,
            Password,
            ReturnUrl,
            cancellationToken
        );
        Assert.Equal(LoginSecondFactorPath, ReadLocation(passwordResponse).AbsolutePath);
        Assert.Null(ReadCookie(passwordResponse, InteractiveLogin.SessionCookieName));
        var pending = ReadCookie(passwordResponse, PendingCookieName);
        Assert.NotNull(pending);

        using var chosen = await InteractiveLogin.PostFormAsync(
            client,
            LoginPath,
            LoginSecondFactorPath,
            sessionCookie: null,
            new Dictionary<string, string> { ["kind"] = RecoveryCodeKind },
            new Dictionary<string, string> { ["Cookie"] = $"{PendingCookieName}={pending}" },
            cancellationToken
        );
        Assert.Equal(LoginCodePath, ReadLocation(chosen).AbsolutePath);
        var renewed = ReadCookie(chosen, PendingCookieName);
        Assert.NotNull(renewed);
        return renewed;
    }

    private static async ValueTask<(Uri Location, string? SessionCookie)> PostSignInCodeAsync(
        HttpClient client,
        string pendingCookie,
        string code,
        CancellationToken cancellationToken
    )
    {
        using var response = await InteractiveLogin.PostFormAsync(
            client,
            LoginPath,
            LoginCodePath,
            sessionCookie: null,
            new Dictionary<string, string> { ["code"] = code, ["action"] = "verify" },
            new Dictionary<string, string> { ["Cookie"] = $"{PendingCookieName}={pendingCookie}" },
            cancellationToken
        );
        return (ReadLocation(response), ReadCookie(response, InteractiveLogin.SessionCookieName));
    }

    // Signs in with the password and a recovery code, and returns the session cookie.
    private static async ValueTask<string> SignInWithRecoveryCodeAsync(
        HttpClient client,
        string code,
        CancellationToken cancellationToken
    )
    {
        var pendingCookie = await ChooseRecoveryCodesAsync(client, cancellationToken);
        var (location, sessionCookie) = await PostSignInCodeAsync(
            client,
            pendingCookie,
            code,
            cancellationToken
        );
        Assert.Equal(ReturnUrl, location.AbsolutePath);
        Assert.NotNull(sessionCookie);
        return sessionCookie;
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

    #region Generation Tests

    [Fact]
    public async Task Generation_AccountWithAnAuthenticator_ShowsTenCodesAndCountsThem()
    {
        await using var factory = new StandingClockApplicationFactory();
        var client = CreateClient(factory);
        var sessionCookie = await SeedAccountWithAuthenticatorAsync(
            factory,
            client,
            CancellationToken.None
        );
        var before = await GetPageAsync(
            client,
            SecurityPath,
            sessionCookie,
            CancellationToken.None
        );
        Assert.Contains($"value=\"{RecoveryCodeKind}\"", before, StringComparison.Ordinal);
        Assert.DoesNotContain("data-remaining-codes", before, StringComparison.Ordinal);

        var codes = await GenerateAsync(client, sessionCookie, CancellationToken.None);

        Assert.Equal(CodesPerSet, codes.Distinct(StringComparer.Ordinal).Count());
        var after = await GetPageAsync(client, SecurityPath, sessionCookie, CancellationToken.None);
        Assert.Contains("data-remaining-codes=\"10\"", after, StringComparison.Ordinal);
        foreach (var code in codes)
        {
            Assert.DoesNotContain(code, after, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Generation_Again_RefusesACodeOfTheOldSet()
    {
        await using var factory = new StandingClockApplicationFactory();
        var client = CreateClient(factory);
        var sessionCookie = await SeedAccountWithAuthenticatorAsync(
            factory,
            client,
            CancellationToken.None
        );
        var oldCodes = await GenerateAsync(client, sessionCookie, CancellationToken.None);
        var newCodes = await GenerateAsync(client, sessionCookie, CancellationToken.None);
        Assert.Empty(oldCodes.Intersect(newCodes, StringComparer.Ordinal));
        var pendingCookie = await ChooseRecoveryCodesAsync(client, CancellationToken.None);

        var (refused, refusedSession) = await PostSignInCodeAsync(
            client,
            pendingCookie,
            oldCodes[0],
            CancellationToken.None
        );

        Assert.NotEqual(ReturnUrl, refused.AbsolutePath);
        Assert.Null(refusedSession);
        var (accepted, acceptedSession) = await PostSignInCodeAsync(
            client,
            pendingCookie,
            newCodes[0],
            CancellationToken.None
        );
        Assert.Equal(ReturnUrl, accepted.AbsolutePath);
        Assert.NotNull(acceptedSession);
    }

    [Fact]
    public async Task Generation_Audits_WithoutACode()
    {
        var recorder = new RecordingAuditEventHandler();
        await using var factory = new StandingClockApplicationFactory();
        await using var host = factory.WithWebHostBuilder(UseRecorder(recorder));
        var client = CreateClient(host);
        var sessionCookie = await SeedAccountWithAuthenticatorAsync(
            factory,
            client,
            CancellationToken.None
        );
        var codes = await GenerateAsync(client, sessionCookie, CancellationToken.None);
        await SignInWithRecoveryCodeAsync(client, codes[0], CancellationToken.None);

        var enrollments = recorder
            .Events.Where(candidate => candidate.EventName == "second_factor.enrollment")
            .ToList();
        Assert.Equal(2, enrollments.Count);
        Assert.NotEmpty(recorder.Events);
        foreach (var audited in recorder.Events)
        {
            var auditedText = JsonSerializer.Serialize<object>(audited);
            foreach (var code in codes)
            {
                var plain = code.Replace("-", string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain(code, auditedText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(plain, auditedText, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task Generation_NoAuthenticatorPostedDirectly_IsRefused()
    {
        await using var factory = new StandingClockApplicationFactory();
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);

        var location = await PostAsync(
            client,
            EnrollBeginPath,
            sessionCookie,
            new Dictionary<string, string> { ["kind"] = RecoveryCodeKind },
            CancellationToken.None
        );

        Assert.Equal(SecurityPath, location.AbsolutePath);
        Assert.Equal(
            "second_factor_unavailable",
            HttpUtility.ParseQueryString(location.Query)["error"]
        );
    }

    [Fact]
    public async Task Generation_NoAuthenticator_IsNotOffered()
    {
        await using var factory = new StandingClockApplicationFactory();
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);

        var page = await GetPageAsync(client, SecurityPath, sessionCookie, CancellationToken.None);

        Assert.Contains("id=\"add-second-factor\"", page, StringComparison.Ordinal);
        Assert.Contains("value=\"totp\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain($"value=\"{RecoveryCodeKind}\"", page, StringComparison.Ordinal);
    }

    #endregion

    #region Sign-in Tests

    [Fact]
    public async Task SignIn_RecoveryCode_SignsInAndSpendsIt()
    {
        await using var factory = new StandingClockApplicationFactory();
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        var client = CreateClient(factory);
        var firstSession = await SeedAccountWithAuthenticatorAsync(
            factory,
            client,
            CancellationToken.None
        );
        var codes = await GenerateAsync(client, firstSession, CancellationToken.None);

        var sessionCookie = await SignInWithRecoveryCodeAsync(
            client,
            codes[0],
            CancellationToken.None
        );

        var payload = await ReadIdTokenPayloadAsync(client, sessionCookie, CancellationToken.None);
        var amr = payload
            .GetProperty("amr")
            .EnumerateArray()
            .Select(item => item.GetString())
            .ToList();
        Assert.Contains("pwd", amr);
        Assert.Contains("otp", amr);
        Assert.Contains("mfa", amr);
        var page = await GetPageAsync(client, SecurityPath, sessionCookie, CancellationToken.None);
        Assert.Contains("data-remaining-codes=\"9\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SignIn_SameCodeTwice_RefusesTheSecond()
    {
        await using var factory = new StandingClockApplicationFactory();
        var client = CreateClient(factory);
        var firstSession = await SeedAccountWithAuthenticatorAsync(
            factory,
            client,
            CancellationToken.None
        );
        var codes = await GenerateAsync(client, firstSession, CancellationToken.None);
        await SignInWithRecoveryCodeAsync(client, codes[0], CancellationToken.None);
        var pendingCookie = await ChooseRecoveryCodesAsync(client, CancellationToken.None);

        var (location, sessionCookie) = await PostSignInCodeAsync(
            client,
            pendingCookie,
            codes[0],
            CancellationToken.None
        );

        Assert.NotEqual(ReturnUrl, location.AbsolutePath);
        Assert.Null(sessionCookie);
        var (nextLocation, nextSession) = await PostSignInCodeAsync(
            client,
            pendingCookie,
            codes[1],
            CancellationToken.None
        );
        Assert.Equal(ReturnUrl, nextLocation.AbsolutePath);
        Assert.NotNull(nextSession);
    }

    #endregion

    // A host whose clock stands still, so a code is judged in the time step it was computed in. Every host made from it
    // with WithWebHostBuilder shares the clock, so the tenant keys that one host creates are never dated after the time
    // of another.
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
}
