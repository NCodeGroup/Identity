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
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Host;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// A signed-in end user enrolls an authenticator app from the security page, which then completes their sign-ins, and
// removes it again after confirming themselves (ADR-1566 and ADR-1567).
public partial class InteractiveSecurityTests
{
    private const string UserName = "security-user";
    private const string Password = "security-user-password-1";
    private const string Email = "security-user@example.test";
    private const string ClientId = "it-security-public";
    private const string RedirectUri = "https://client.example/callback";
    private const string ReturnUrl = "/foo";
    private const string LoginPath = "/account/login";
    private const string LoginCodePath = "/account/login/code";
    private const string SecurityPath = "/account/security";
    private const string ConfirmPath = "/account/security/confirm";
    private const string EnrollPath = "/account/security/enroll";
    private const string EnrollBeginPath = "/account/security/enroll/begin";
    private const string RemovePath = "/account/security/remove";
    private const string PendingCookieName = "__Host-NCode.Identity.Interactive.PendingSignIn";

    private static TimeSpan MailTimeout { get; } = TimeSpan.FromSeconds(15);

    #region Scaffolding

    private static Action<IWebHostBuilder> UseServices(
        RecordingAuditEventHandler recorder,
        CapturingMailTransport transport
    ) =>
        builder =>
            builder.ConfigureTestServices(serviceCollection =>
            {
                serviceCollection.AddSingleton<IEventHandler<IAuditEvent>>(recorder);
                serviceCollection.Replace(ServiceDescriptor.Singleton<IMailTransport>(transport));
            });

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

    // Begins the enrollment of an authenticator app and returns the address of its page with the key it shows.
    private static async ValueTask<(Uri Location, string SetupKey)> BeginEnrollmentAsync(
        HttpClient client,
        string sessionCookie,
        CancellationToken cancellationToken
    )
    {
        var location = await PostAsync(
            client,
            EnrollBeginPath,
            sessionCookie,
            new Dictionary<string, string> { ["kind"] = "totp" },
            cancellationToken
        );
        Assert.Equal(EnrollPath, location.AbsolutePath);
        var page = await GetPageAsync(
            client,
            location.PathAndQuery,
            sessionCookie,
            cancellationToken
        );
        var match = SetupKeyRegex().Match(page);
        Assert.True(match.Success, page);
        return (location, match.Groups[1].Value);
    }

    [GeneratedRegex("<code id=\"setup-key\">([A-Z2-7 ]+)</code>")]
    private static partial Regex SetupKeyRegex();

    private static ValueTask<Uri> ConfirmEnrollmentAsync(
        HttpClient client,
        Uri enrollLocation,
        string sessionCookie,
        string code,
        CancellationToken cancellationToken
    )
    {
        var flow = HttpUtility.ParseQueryString(enrollLocation.Query)["flow"];
        Assert.NotNull(flow);
        return PostAsync(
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
    }

    // Enrolls an authenticator app with the code of the previous time step, so the code of the current one still
    // completes a sign-in, and returns its key.
    private static async ValueTask<string> EnrollAsync(
        HttpClient client,
        TimeProvider clock,
        string sessionCookie,
        CancellationToken cancellationToken
    )
    {
        var (location, setupKey) = await BeginEnrollmentAsync(
            client,
            sessionCookie,
            cancellationToken
        );
        var enrolled = await ConfirmEnrollmentAsync(
            client,
            location,
            sessionCookie,
            ComputeCode(clock, setupKey, stepOffset: -1),
            cancellationToken
        );
        Assert.Equal(SecurityPath + "?status=enrolled", enrolled.PathAndQuery);
        return setupKey;
    }

    private static ValueTask<string> SignInAsync(
        HttpClient client,
        CancellationToken cancellationToken
    ) => InteractiveLogin.SignInAsync(client, UserName, Password, cancellationToken);

    // Seeds the account, enrolls an authenticator app in a session of its own and returns the app's key.
    private static async ValueTask<string> SeedEnrolledAccountAsync(
        StandingClockApplicationFactory factory,
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        await factory.SeedLocalAccountAsync(UserName, Password, cancellationToken);
        var sessionCookie = await SignInAsync(client, cancellationToken);
        return await EnrollAsync(client, factory.Clock, sessionCookie, cancellationToken);
    }

    // Posts the password form of an account that holds an authenticator, and returns the pending sign-in cookie.
    private static async ValueTask<string> SubmitPasswordAsync(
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
        Assert.Equal(LoginCodePath, ReadLocation(response).AbsolutePath);
        Assert.Null(ReadCookie(response, InteractiveLogin.SessionCookieName));
        var pending = ReadCookie(response, PendingCookieName);
        Assert.NotNull(pending);
        return pending;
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

    // Signs in to an account that holds an authenticator, and returns the session cookie.
    private static async ValueTask<string> SignInWithCodeAsync(
        HttpClient client,
        string code,
        CancellationToken cancellationToken
    )
    {
        var pendingCookie = await SubmitPasswordAsync(client, cancellationToken);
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

    // Confirms the end user of a session with the password, which asks for the one authenticator, and then with its
    // code.
    private static async ValueTask ConfirmAsync(
        HttpClient client,
        string sessionCookie,
        string code,
        CancellationToken cancellationToken
    )
    {
        var confirmPage = ConfirmPath + "?ReturnUrl=%2Faccount%2Fsecurity";
        var asked = await PostAsync(
            client,
            ConfirmPath,
            sessionCookie,
            new Dictionary<string, string>
            {
                ["password"] = Password,
                ["ReturnUrl"] = SecurityPath,
            },
            cancellationToken
        );
        Assert.Equal(confirmPage, asked.PathAndQuery);
        var codePage = await GetPageAsync(client, confirmPage, sessionCookie, cancellationToken);
        Assert.Contains("id=\"confirm-code\"", codePage, StringComparison.Ordinal);
        var confirmed = await PostAsync(
            client,
            ConfirmPath,
            sessionCookie,
            new Dictionary<string, string> { ["code"] = code, ["ReturnUrl"] = SecurityPath },
            cancellationToken
        );
        Assert.Equal(confirmPage, confirmed.PathAndQuery);
    }

    private static ValueTask<Uri> RemoveAsync(
        HttpClient client,
        string sessionCookie,
        string credentialId,
        CancellationToken cancellationToken
    ) =>
        PostAsync(
            client,
            RemovePath,
            sessionCookie,
            new Dictionary<string, string> { ["credential_id"] = credentialId },
            cancellationToken
        );

    private static async ValueTask<
        IReadOnlyList<PersistedLocalAccountCredential>
    > GetCredentialsAsync(
        HostApplicationFactory factory,
        string localAccountId,
        CancellationToken cancellationToken
    )
    {
        using var scope = factory.CreateTenantScope();
        var storeManagerFactory = scope.ServiceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        var connection = await HostApplicationFactory.GetLocalConnectionAsync(
            storeManager,
            cancellationToken
        );
        var credentialStore = scope
            .ServiceProvider.GetRequiredService<LocalAccountStoreCatalog>()
            .GetCredentialStoreOrDefault(storeManager, connection);
        Assert.NotNull(credentialStore);
        return await credentialStore.GetByAccountAsync(localAccountId, cancellationToken);
    }

    private static async ValueTask<HttpStatusCode> GetMeStatusAsync(
        HttpClient client,
        string sessionCookie,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/account/me");
        request.Headers.Add("Cookie", $"{InteractiveLogin.SessionCookieName}={sessionCookie}");
        using var response = await client.SendAsync(request, cancellationToken);
        return response.StatusCode;
    }

    private static async ValueTask<JsonElement> GetMeAsync(
        HttpClient client,
        string sessionCookie,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/account/me");
        request.Headers.Add("Cookie", $"{InteractiveLogin.SessionCookieName}={sessionCookie}");
        using var response = await client.SendAsync(request, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonElement.Parse(body);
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

    #region Enrollment Tests

    [Fact]
    public async Task Enrollment_CodeOfTheShownKey_ActivatesAuditsAndMailsTheAuthenticator()
    {
        var recorder = new RecordingAuditEventHandler();
        var transport = new CapturingMailTransport();
        await using var factory = new StandingClockApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            Email,
            emailVerified: true,
            CancellationToken.None
        );
        await using var host = factory.WithWebHostBuilder(UseServices(recorder, transport));
        var client = CreateClient(host);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);

        var setupKey = await EnrollAsync(
            client,
            factory.Clock,
            sessionCookie,
            CancellationToken.None
        );

        var credentials = await GetCredentialsAsync(
            factory,
            localAccountId,
            CancellationToken.None
        );
        var credential = Assert.Single(credentials);
        Assert.Equal("totp", credential.Kind);
        Assert.Equal("My phone", credential.Name);
        var page = await GetPageAsync(
            client,
            SecurityPath + "?status=enrolled",
            sessionCookie,
            CancellationToken.None
        );
        Assert.Contains("My phone", page, StringComparison.Ordinal);
        Assert.Contains("Your second factor was added.", page, StringComparison.Ordinal);
        Assert.DoesNotContain(setupKey, page, StringComparison.Ordinal);

        var audited = Assert.Single(
            recorder.Events,
            candidate => candidate.EventName == "second_factor.enrollment"
        );
        var auditedText = JsonSerializer.Serialize<object>(audited);
        Assert.Contains(credential.CredentialId, auditedText, StringComparison.Ordinal);
        Assert.DoesNotContain("My phone", auditedText, StringComparison.Ordinal);
        Assert.DoesNotContain(
            setupKey.Replace(" ", string.Empty, StringComparison.Ordinal),
            auditedText,
            StringComparison.Ordinal
        );
        var mail = await transport.WaitForMessageToAsync(
            Email,
            MailTimeout,
            CancellationToken.None
        );
        Assert.Contains("second factor", mail.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Enrollment_WrongCodes_EndTheEnrollmentAtTheFifth()
    {
        await using var factory = new StandingClockApplicationFactory();
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        var (location, _) = await BeginEnrollmentAsync(
            client,
            sessionCookie,
            CancellationToken.None
        );

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var refused = await ConfirmEnrollmentAsync(
                client,
                location,
                sessionCookie,
                "not a code",
                CancellationToken.None
            );

            var error = HttpUtility.ParseQueryString(refused.Query)["error"];
            Assert.Equal(attempt < 5 ? "invalid_code" : "enrollment_ended", error);
            Assert.Equal(attempt < 5 ? EnrollPath : SecurityPath, refused.AbsolutePath);
        }
    }

    [Fact]
    public async Task Enrollment_RightCodeAfterFiveWrongOnes_StoresNothing()
    {
        await using var factory = new StandingClockApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        var (location, setupKey) = await BeginEnrollmentAsync(
            client,
            sessionCookie,
            CancellationToken.None
        );
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            await ConfirmEnrollmentAsync(
                client,
                location,
                sessionCookie,
                "not a code",
                CancellationToken.None
            );
        }

        var late = await ConfirmEnrollmentAsync(
            client,
            location,
            sessionCookie,
            ComputeCode(factory.Clock, setupKey, stepOffset: 0),
            CancellationToken.None
        );

        Assert.Equal(SecurityPath + "?error=enrollment_ended", late.PathAndQuery);
        Assert.Empty(await GetCredentialsAsync(factory, localAccountId, CancellationToken.None));
    }

    [Fact]
    public async Task Enrollment_FromAnotherSession_EndsWithoutShowingTheKey()
    {
        await using var factory = new StandingClockApplicationFactory();
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        var (location, _) = await BeginEnrollmentAsync(
            client,
            sessionCookie,
            CancellationToken.None
        );
        var otherCookie = await SignInAsync(client, CancellationToken.None);

        using var request = new HttpRequestMessage(HttpMethod.Get, location.PathAndQuery);
        request.Headers.Add("Cookie", $"{InteractiveLogin.SessionCookieName}={otherCookie}");
        using var response = await client.SendAsync(request, CancellationToken.None);

        Assert.Equal(SecurityPath + "?error=enrollment_ended", ReadLocation(response).PathAndQuery);
    }

    [Fact]
    public async Task Enrollment_KindIsOff_IsNotOffered()
    {
        await using var factory = new StandingClockApplicationFactory();
        await factory.SeedTenantSettingsAsync(
            new Dictionary<string, object>
            {
                [OpenIdSettingNames.TotpEnabled] = false,
                [OpenIdSettingNames.PasskeyEnabled] = false,
            },
            CancellationToken.None
        );
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);

        var page = await GetPageAsync(client, SecurityPath, sessionCookie, CancellationToken.None);
        var refused = await PostAsync(
            client,
            EnrollBeginPath,
            sessionCookie,
            new Dictionary<string, string> { ["kind"] = "totp" },
            CancellationToken.None
        );

        Assert.DoesNotContain("id=\"add-second-factor\"", page, StringComparison.Ordinal);
        Assert.Equal(SecurityPath + "?error=second_factor_unavailable", refused.PathAndQuery);
    }

    [Theory]
    [InlineData(ConfirmPath)]
    [InlineData(EnrollBeginPath)]
    [InlineData(EnrollPath)]
    [InlineData(RemovePath)]
    public async Task Post_WithoutTheAntiforgeryToken_IsRefusedAndChangesNothing(string path)
    {
        await using var factory = new StandingClockApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        await EnrollAsync(client, factory.Clock, sessionCookie, CancellationToken.None);
        var held = await GetCredentialsAsync(factory, localAccountId, CancellationToken.None);
        var credential = Assert.Single(held);
        var (location, pendingKey) = await BeginEnrollmentAsync(
            client,
            sessionCookie,
            CancellationToken.None
        );
        var flow = HttpUtility.ParseQueryString(location.Query)["flow"];
        Assert.NotNull(flow);

        // The session has its proof and every field is right, so the missing token alone refuses each post.
        var fields = new Dictionary<string, string>
        {
            ["kind"] = "totp",
            ["password"] = Password,
            ["flow"] = flow,
            ["code"] = ComputeCode(factory.Clock, pendingKey, stepOffset: 0),
            ["name"] = "My other phone",
            ["credential_id"] = credential.CredentialId,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("Cookie", $"{InteractiveLogin.SessionCookieName}={sessionCookie}");
        request.Content = new FormUrlEncodedContent(fields);
        using var response = await client.SendAsync(request, CancellationToken.None);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var kept = await GetCredentialsAsync(factory, localAccountId, CancellationToken.None);
        Assert.Equal(credential.CredentialId, Assert.Single(kept).CredentialId);
    }

    #endregion

    #region Removal Tests

    [Fact]
    public async Task Removal_SessionProvenByThePasswordAlone_AsksForTheCodeAndRemovesNothing()
    {
        await using var factory = new StandingClockApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var otherCookie = await SignInAsync(client, CancellationToken.None);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        await EnrollAsync(client, factory.Clock, sessionCookie, CancellationToken.None);
        var credential = Assert.Single(
            await GetCredentialsAsync(factory, localAccountId, CancellationToken.None)
        );

        var unproven = await RemoveAsync(
            client,
            otherCookie,
            credential.CredentialId,
            CancellationToken.None
        );

        Assert.Equal(ConfirmPath, unproven.AbsolutePath);
        Assert.Single(await GetCredentialsAsync(factory, localAccountId, CancellationToken.None));
    }

    [Fact]
    public async Task Removal_ConfirmedSession_DeletesTheAuthenticatorAndEndsTheOtherSessions()
    {
        await using var factory = new StandingClockApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var otherCookie = await SignInAsync(client, CancellationToken.None);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        var setupKey = await EnrollAsync(
            client,
            factory.Clock,
            sessionCookie,
            CancellationToken.None
        );
        var credential = Assert.Single(
            await GetCredentialsAsync(factory, localAccountId, CancellationToken.None)
        );
        var code = ComputeCode(factory.Clock, setupKey, stepOffset: 0);
        await ConfirmAsync(client, otherCookie, code, CancellationToken.None);

        var removed = await RemoveAsync(
            client,
            otherCookie,
            credential.CredentialId,
            CancellationToken.None
        );

        Assert.Equal(SecurityPath + "?status=removed", removed.PathAndQuery);
        Assert.Empty(await GetCredentialsAsync(factory, localAccountId, CancellationToken.None));
        Assert.Equal(
            HttpStatusCode.OK,
            await GetMeStatusAsync(client, otherCookie, CancellationToken.None)
        );
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            await GetMeStatusAsync(client, sessionCookie, CancellationToken.None)
        );
    }

    [Fact]
    public async Task Removal_ConfirmedSession_AuditsTheConfirmationAndTheRemoval()
    {
        var recorder = new RecordingAuditEventHandler();
        var transport = new CapturingMailTransport();
        await using var factory = new StandingClockApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        await using var host = factory.WithWebHostBuilder(UseServices(recorder, transport));
        var client = CreateClient(host);
        var otherCookie = await SignInAsync(client, CancellationToken.None);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        var setupKey = await EnrollAsync(
            client,
            factory.Clock,
            sessionCookie,
            CancellationToken.None
        );
        var credential = Assert.Single(
            await GetCredentialsAsync(factory, localAccountId, CancellationToken.None)
        );
        var code = ComputeCode(factory.Clock, setupKey, stepOffset: 0);
        await ConfirmAsync(client, otherCookie, code, CancellationToken.None);

        await RemoveAsync(client, otherCookie, credential.CredentialId, CancellationToken.None);

        Assert.Single(
            recorder.Events,
            candidate => candidate.EventName == "subject.reauthentication"
        );
        Assert.Single(recorder.Events, candidate => candidate.EventName == "subject.second_factor");
        Assert.Single(recorder.Events, candidate => candidate.EventName == "second_factor.removal");
    }

    [Fact]
    public async Task Removal_OfTheLastAuthenticator_LetsThePasswordAloneSignIn()
    {
        await using var factory = new StandingClockApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        await EnrollAsync(client, factory.Clock, sessionCookie, CancellationToken.None);
        var credential = Assert.Single(
            await GetCredentialsAsync(factory, localAccountId, CancellationToken.None)
        );
        var removed = await RemoveAsync(
            client,
            sessionCookie,
            credential.CredentialId,
            CancellationToken.None
        );
        Assert.Equal(SecurityPath + "?status=removed", removed.PathAndQuery);

        var newCookie = await SignInAsync(client, CancellationToken.None);

        Assert.Equal(
            HttpStatusCode.OK,
            await GetMeStatusAsync(client, newCookie, CancellationToken.None)
        );
    }

    #endregion

    #region Sign-in Tests

    [Fact]
    public async Task SignIn_PendingEnrollment_NeedsNoCode()
    {
        await using var factory = new StandingClockApplicationFactory();
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var firstCookie = await SignInAsync(client, CancellationToken.None);
        await BeginEnrollmentAsync(client, firstCookie, CancellationToken.None);

        var sessionCookie = await SignInAsync(client, CancellationToken.None);

        Assert.Equal(
            HttpStatusCode.OK,
            await GetMeStatusAsync(client, sessionCookie, CancellationToken.None)
        );
    }

    [Fact]
    public async Task SignIn_CodeOutsideTheWindow_IsRefused()
    {
        await using var factory = new StandingClockApplicationFactory();
        var client = CreateClient(factory);
        var setupKey = await SeedEnrolledAccountAsync(factory, client, CancellationToken.None);
        var pendingCookie = await SubmitPasswordAsync(client, CancellationToken.None);

        var (location, sessionCookie) = await PostSignInCodeAsync(
            client,
            pendingCookie,
            ComputeCode(factory.Clock, setupKey, stepOffset: -3),
            CancellationToken.None
        );

        Assert.Equal(LoginCodePath + "?error=invalid_code", location.PathAndQuery);
        Assert.Null(sessionCookie);
    }

    [Fact]
    public async Task SignIn_CodeThatSignedInBefore_IsRefused()
    {
        await using var factory = new StandingClockApplicationFactory();
        var client = CreateClient(factory);
        var setupKey = await SeedEnrolledAccountAsync(factory, client, CancellationToken.None);
        var code = ComputeCode(factory.Clock, setupKey, stepOffset: 0);
        await SignInWithCodeAsync(client, code, CancellationToken.None);
        var pendingCookie = await SubmitPasswordAsync(client, CancellationToken.None);

        var (location, sessionCookie) = await PostSignInCodeAsync(
            client,
            pendingCookie,
            code,
            CancellationToken.None
        );

        Assert.Equal(LoginCodePath + "?error=invalid_code", location.PathAndQuery);
        Assert.Null(sessionCookie);
    }

    [Fact]
    public async Task SignIn_CurrentCode_TellsTheAccountPageOfSecondFactors()
    {
        await using var factory = new StandingClockApplicationFactory();
        var client = CreateClient(factory);
        var setupKey = await SeedEnrolledAccountAsync(factory, client, CancellationToken.None);
        var code = ComputeCode(factory.Clock, setupKey, stepOffset: 0);

        var sessionCookie = await SignInWithCodeAsync(client, code, CancellationToken.None);

        var me = await GetMeAsync(client, sessionCookie, CancellationToken.None);
        Assert.True(me.GetProperty("secondFactors").GetBoolean());
    }

    [Fact]
    public async Task SignIn_CurrentCode_IssuesTheMultiFactorAmrAndAcr()
    {
        await using var factory = new StandingClockApplicationFactory();
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        var client = CreateClient(factory);
        var setupKey = await SeedEnrolledAccountAsync(factory, client, CancellationToken.None);
        var code = ComputeCode(factory.Clock, setupKey, stepOffset: 0);

        var sessionCookie = await SignInWithCodeAsync(client, code, CancellationToken.None);

        var payload = await ReadIdTokenPayloadAsync(client, sessionCookie, CancellationToken.None);
        var amr = payload
            .GetProperty("amr")
            .EnumerateArray()
            .Select(item => item.GetString())
            .ToList();
        Assert.Contains("pwd", amr);
        Assert.Contains("otp", amr);
        Assert.Contains("mfa", amr);
        Assert.Equal(
            "http://schemas.openid.net/pape/policies/2007/06/multi-factor",
            payload.GetProperty("acr").GetString()
        );
    }

    [Fact]
    public async Task SignIn_CurrentCode_AuditsTheFactorWithoutTheCode()
    {
        var recorder = new RecordingAuditEventHandler();
        var transport = new CapturingMailTransport();
        await using var factory = new StandingClockApplicationFactory();
        await using var host = factory.WithWebHostBuilder(UseServices(recorder, transport));
        var client = CreateClient(host);
        var setupKey = await SeedEnrolledAccountAsync(factory, client, CancellationToken.None);
        var code = ComputeCode(factory.Clock, setupKey, stepOffset: 0);

        await SignInWithCodeAsync(client, code, CancellationToken.None);

        Assert.Single(recorder.Events, candidate => candidate.EventName == "subject.second_factor");
        foreach (var audited in recorder.Events)
        {
            var auditedText = JsonSerializer.Serialize<object>(audited);
            Assert.DoesNotContain($"\"{code}\"", auditedText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SignIn_TooManyWrongCodes_EndsThePendingSignIn()
    {
        await using var factory = new StandingClockApplicationFactory();
        await factory.SeedTenantSettingsAsync(
            new Dictionary<string, object> { [OpenIdSettingNames.PasswordFailedAttemptsLimit] = 2 },
            CancellationToken.None
        );
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        var client = CreateClient(factory);
        var firstCookie = await SignInAsync(client, CancellationToken.None);
        var setupKey = await EnrollAsync(
            client,
            factory.Clock,
            firstCookie,
            CancellationToken.None
        );
        var pendingCookie = await SubmitPasswordAsync(client, CancellationToken.None);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var (refused, _) = await PostSignInCodeAsync(
                client,
                pendingCookie,
                "not a code",
                CancellationToken.None
            );
            Assert.Equal(LoginCodePath + "?error=invalid_code", refused.PathAndQuery);
        }

        var (location, sessionCookie) = await PostSignInCodeAsync(
            client,
            pendingCookie,
            ComputeCode(factory.Clock, setupKey, stepOffset: 0),
            CancellationToken.None
        );

        Assert.Equal(LoginPath, location.AbsolutePath);
        var error = HttpUtility.ParseQueryString(location.Query)["error"];
        Assert.Equal("too_many_attempts", error);
        Assert.Null(sessionCookie);
    }

    #endregion

    // A host whose clock stands still, so a code is judged in the time step it was computed in and the attempts fall in
    // one window. Every host made from it with WithWebHostBuilder shares the clock, so the tenant keys that one host
    // creates are never dated after the time of another.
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
