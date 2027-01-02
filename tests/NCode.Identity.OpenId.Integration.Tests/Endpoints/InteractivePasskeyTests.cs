// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.Events;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Host;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.WebAuthn.TestSupport;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// A signed-in end user registers a passkey from the security page, sees it listed, renames it and removes it again, and
// signs in and confirms themselves with it (ADR-1566 and ADR-1568).
public partial class InteractivePasskeyTests
{
    private const string UserName = "passkey-user";
    private const string Password = "passkey-user-password-1";
    private const string Origin = "http://localhost";
    private const string LoginPath = "/account/login";
    private const string SecurityPath = "/account/security";
    private const string EnrollPath = "/account/security/enroll";
    private const string EnrollBeginPath = "/account/security/enroll/begin";
    private const string RemovePath = "/account/security/remove";
    private const string RenamePath = "/account/security/rename";
    private const string LoginCodePath = "/account/login/code";
    private const string ConfirmPath = "/account/security/confirm";
    private const string ReturnUrl = "/foo";
    private const string ClientId = "it-passkey-public";
    private const string RedirectUri = "https://client.example/callback";
    private const string PendingCookieName = "__Host-NCode.Identity.Interactive.PendingSignIn";

    #region Scaffolding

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

    private static Action<IWebHostBuilder> UseRecorder(RecordingAuditEventHandler recorder) =>
        builder =>
            builder.ConfigureTestServices(serviceCollection =>
                serviceCollection.AddSingleton<IEventHandler<IAuditEvent>>(recorder)
            );

    // Begins the registration of a passkey and returns the address of its page with the options it carries.
    private static async ValueTask<(Uri Location, string Options)> BeginEnrollmentAsync(
        HttpClient client,
        string sessionCookie,
        CancellationToken cancellationToken
    )
    {
        var location = await PostAsync(
            client,
            EnrollBeginPath,
            sessionCookie,
            new Dictionary<string, string> { ["kind"] = "passkey" },
            cancellationToken
        );
        Assert.Equal(EnrollPath, location.AbsolutePath);
        var page = await GetPageAsync(
            client,
            location.PathAndQuery,
            sessionCookie,
            cancellationToken
        );
        var match = OptionsRegex().Match(page);
        Assert.True(match.Success, page);
        return (location, HttpUtility.HtmlDecode(match.Groups[1].Value));
    }

    [GeneratedRegex("data-webauthn-options=\"([^\"]*)\"")]
    private static partial Regex OptionsRegex();

    private static ValueTask<Uri> PostRegistrationAsync(
        HttpClient client,
        Uri enrollLocation,
        string sessionCookie,
        string response,
        string name,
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
                ["kind"] = "passkey",
                ["flow"] = flow,
                ["code"] = response,
                ["name"] = name,
            },
            cancellationToken
        );
    }

    // Registers the passkey of the authenticator and returns the address the host redirects to.
    private static async ValueTask<Uri> RegisterAsync(
        HttpClient client,
        WebAuthnTestAuthenticator authenticator,
        string sessionCookie,
        string name,
        CancellationToken cancellationToken
    )
    {
        var (location, options) = await BeginEnrollmentAsync(
            client,
            sessionCookie,
            cancellationToken
        );
        var response = authenticator.CreateRegistrationResponse(options, Origin);
        return await PostRegistrationAsync(
            client,
            location,
            sessionCookie,
            response,
            name,
            cancellationToken
        );
    }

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

    private static string MutateClientData(string json, string property, string value)
    {
        var node = JsonNode.Parse(json);
        Assert.NotNull(node);
        node[property] = value;
        return node.ToJsonString();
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

    private static string ReadOptions(string page)
    {
        var match = OptionsRegex().Match(page);
        Assert.True(match.Success, page);
        return HttpUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static string ChangeRelyingParty(string options, string rpId)
    {
        var node = JsonNode.Parse(options);
        Assert.NotNull(node);
        node["rpId"] = rpId;
        return node.ToJsonString();
    }

    // Posts the password form of an account that holds a passkey, and returns the pending sign-in cookie.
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

    // Begins a sign-in with the password and returns the pending sign-in cookie and the options its page carries.
    private static async ValueTask<(string PendingCookie, string Options)> BeginSignInAsync(
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        var pendingCookie = await SubmitPasswordAsync(client, cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, LoginCodePath);
        request.Headers.Add("Cookie", $"{PendingCookieName}={pendingCookie}");
        using var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        return (pendingCookie, ReadOptions(body));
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

    // Signs in with the password and the authenticator's answer, and returns the session cookie.
    private static async ValueTask<string> SignInWithPasskeyAsync(
        HttpClient client,
        WebAuthnTestAuthenticator authenticator,
        CancellationToken cancellationToken
    )
    {
        var (pendingCookie, options) = await BeginSignInAsync(client, cancellationToken);
        var (location, sessionCookie) = await PostSignInCodeAsync(
            client,
            pendingCookie,
            authenticator.CreateAuthenticationResponse(options, Origin),
            cancellationToken
        );
        Assert.Equal(ReturnUrl, location.AbsolutePath);
        Assert.NotNull(sessionCookie);
        return sessionCookie;
    }

    private static async ValueTask AssertSignInRefusedAsync(
        HttpClient client,
        string pendingCookie,
        string response,
        CancellationToken cancellationToken
    )
    {
        var (location, sessionCookie) = await PostSignInCodeAsync(
            client,
            pendingCookie,
            response,
            cancellationToken
        );

        Assert.Equal(LoginCodePath, location.AbsolutePath);
        Assert.StartsWith("error=", location.Query.TrimStart('?'), StringComparison.Ordinal);
        Assert.Null(sessionCookie);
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

    // Seeds the account and registers the passkey of the authenticator in a session of its own.
    private static async ValueTask<string> SeedRegisteredAccountAsync(
        HostApplicationFactory factory,
        HttpClient client,
        WebAuthnTestAuthenticator authenticator,
        CancellationToken cancellationToken
    )
    {
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            cancellationToken
        );
        var sessionCookie = await SignInAsync(client, cancellationToken);
        await RegisterAsync(client, authenticator, sessionCookie, "My passkey", cancellationToken);
        return localAccountId;
    }

    #endregion

    #region Enrollment Tests

    [Fact]
    public async Task Enrollment_ResponseOfTheAuthenticator_ListsThePasskey()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        await using var factory = new HostApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);

        var enrolled = await RegisterAsync(
            client,
            authenticator,
            sessionCookie,
            "My passkey",
            CancellationToken.None
        );

        Assert.Equal(SecurityPath + "?status=enrolled", enrolled.PathAndQuery);
        var credential = Assert.Single(
            await GetCredentialsAsync(factory, localAccountId, CancellationToken.None)
        );
        Assert.Equal("passkey", credential.Kind);
        var page = await GetPageAsync(client, SecurityPath, sessionCookie, CancellationToken.None);
        Assert.Contains("My passkey", page, StringComparison.Ordinal);
        Assert.Contains("Passkey", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enrollment_WrongChallenge_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator
        {
            ClientDataMutator = json => MutateClientData(json, "challenge", "d3Jvbmc"),
        };

        await AssertRefusedAsync(authenticator, rpIdOverride: null, CancellationToken.None);
    }

    [Fact]
    public async Task Enrollment_WrongOrigin_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator
        {
            ClientDataMutator = json => MutateClientData(json, "origin", "https://evil.example"),
        };

        await AssertRefusedAsync(authenticator, rpIdOverride: null, CancellationToken.None);
    }

    [Fact]
    public async Task Enrollment_WrongRelyingPartyHash_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator();

        await AssertRefusedAsync(
            authenticator,
            rpIdOverride: "other.example",
            CancellationToken.None
        );
    }

    [Fact]
    public async Task Enrollment_Audits_WithoutCredentialData()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        var recorder = new RecordingAuditEventHandler();
        await using var factory = new HostApplicationFactory();
        await factory.SeedLocalAccountAsync(UserName, Password, CancellationToken.None);
        await using var host = factory.WithWebHostBuilder(UseRecorder(recorder));
        var client = CreateClient(host);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);

        await RegisterAsync(
            client,
            authenticator,
            sessionCookie,
            "My passkey",
            CancellationToken.None
        );

        var audited = Assert.Single(
            recorder.Events,
            candidate => candidate.EventName == "second_factor.enrollment"
        );
        var auditedText = JsonSerializer.Serialize<object>(audited);
        var publicKey = authenticator.ExportPublicKey();
        Assert.DoesNotContain(
            BinaryTextEncoding.EncodeToString(
                authenticator.CredentialId.Span,
                BinaryTextFormat.Base64UrlStrict
            ),
            auditedText,
            StringComparison.Ordinal
        );
        Assert.NotNull(publicKey.Q.X);
        Assert.DoesNotContain(
            BinaryTextEncoding.EncodeToString(publicKey.Q.X, BinaryTextFormat.Base64UrlStrict),
            auditedText,
            StringComparison.Ordinal
        );
    }

    private static async ValueTask AssertRefusedAsync(
        WebAuthnTestAuthenticator authenticator,
        string? rpIdOverride,
        CancellationToken cancellationToken
    )
    {
        await using var factory = new HostApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            cancellationToken
        );
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, cancellationToken);
        var (location, options) = await BeginEnrollmentAsync(
            client,
            sessionCookie,
            cancellationToken
        );
        if (rpIdOverride is not null)
        {
            var node = JsonNode.Parse(options);
            Assert.NotNull(node);
            node["rp"]!["id"] = rpIdOverride;
            options = node.ToJsonString();
        }

        var response = authenticator.CreateRegistrationResponse(options, Origin);
        var refused = await PostRegistrationAsync(
            client,
            location,
            sessionCookie,
            response,
            "My passkey",
            cancellationToken
        );

        Assert.Equal(SecurityPath, refused.AbsolutePath);
        Assert.Equal("invalid_passkey", HttpUtility.ParseQueryString(refused.Query)["error"]);
        Assert.Empty(await GetCredentialsAsync(factory, localAccountId, cancellationToken));
    }

    #endregion

    #region Rename Tests

    [Fact]
    public async Task Rename_ConfirmedSession_SavesTheName()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        await using var factory = new HostApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        await RegisterAsync(
            client,
            authenticator,
            sessionCookie,
            "My passkey",
            CancellationToken.None
        );
        var credential = Assert.Single(
            await GetCredentialsAsync(factory, localAccountId, CancellationToken.None)
        );

        var renamed = await PostAsync(
            client,
            RenamePath,
            sessionCookie,
            new Dictionary<string, string>
            {
                ["credential_id"] = credential.CredentialId,
                ["name"] = "Laptop key",
            },
            CancellationToken.None
        );

        Assert.Equal(SecurityPath + "?status=renamed", renamed.PathAndQuery);
        var kept = Assert.Single(
            await GetCredentialsAsync(factory, localAccountId, CancellationToken.None)
        );
        Assert.Equal("Laptop key", kept.Name);
    }

    [Fact]
    public async Task Rename_NameTooLong_ShowsTheNameError()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        await using var factory = new HostApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        await RegisterAsync(
            client,
            authenticator,
            sessionCookie,
            "My passkey",
            CancellationToken.None
        );
        var credential = Assert.Single(
            await GetCredentialsAsync(factory, localAccountId, CancellationToken.None)
        );

        var refused = await PostAsync(
            client,
            RenamePath,
            sessionCookie,
            new Dictionary<string, string>
            {
                ["credential_id"] = credential.CredentialId,
                ["name"] = new string('x', 65),
            },
            CancellationToken.None
        );

        Assert.Equal(SecurityPath + "?error=invalid_name", refused.PathAndQuery);
        var page = await GetPageAsync(
            client,
            refused.PathAndQuery,
            sessionCookie,
            CancellationToken.None
        );
        Assert.Contains("Enter a name of at most 64 characters.", page, StringComparison.Ordinal);
        Assert.Contains("My passkey", page, StringComparison.Ordinal);
    }

    #endregion

    #region Removal Tests

    [Fact]
    public async Task Removal_ConfirmedSession_DeletesThePasskey()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        await using var factory = new HostApplicationFactory();
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        var client = CreateClient(factory);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        await RegisterAsync(
            client,
            authenticator,
            sessionCookie,
            "My passkey",
            CancellationToken.None
        );
        var credential = Assert.Single(
            await GetCredentialsAsync(factory, localAccountId, CancellationToken.None)
        );

        var removed = await PostAsync(
            client,
            RemovePath,
            sessionCookie,
            new Dictionary<string, string> { ["credential_id"] = credential.CredentialId },
            CancellationToken.None
        );

        Assert.Equal(SecurityPath + "?status=removed", removed.PathAndQuery);
        Assert.Empty(await GetCredentialsAsync(factory, localAccountId, CancellationToken.None));
    }

    [Fact]
    public async Task Removal_OtherSession_ConfirmsWithThePasskey()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        await using var factory = new HostApplicationFactory();
        var client = CreateClient(factory);
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        var otherCookie = await SignInAsync(client, CancellationToken.None);
        var sessionCookie = await SignInAsync(client, CancellationToken.None);
        await RegisterAsync(
            client,
            authenticator,
            sessionCookie,
            "My passkey",
            CancellationToken.None
        );
        var credential = Assert.Single(
            await GetCredentialsAsync(factory, localAccountId, CancellationToken.None)
        );
        var credentialId = credential.CredentialId;
        var confirmPage = ConfirmPath + "?ReturnUrl=%2Faccount%2Fsecurity";

        var unproven = await PostAsync(
            client,
            RemovePath,
            otherCookie,
            new Dictionary<string, string> { ["credential_id"] = credentialId },
            CancellationToken.None
        );
        Assert.Equal(ConfirmPath, unproven.AbsolutePath);
        await PostAsync(
            client,
            ConfirmPath,
            otherCookie,
            new Dictionary<string, string>
            {
                ["password"] = Password,
                ["ReturnUrl"] = SecurityPath,
            },
            CancellationToken.None
        );
        var codePage = await GetPageAsync(client, confirmPage, otherCookie, CancellationToken.None);
        authenticator.SignCount = 1;
        await PostAsync(
            client,
            ConfirmPath,
            otherCookie,
            new Dictionary<string, string>
            {
                ["code"] = authenticator.CreateAuthenticationResponse(
                    ReadOptions(codePage),
                    Origin
                ),
                ["ReturnUrl"] = SecurityPath,
            },
            CancellationToken.None
        );
        var removed = await PostAsync(
            client,
            RemovePath,
            otherCookie,
            new Dictionary<string, string> { ["credential_id"] = credentialId },
            CancellationToken.None
        );

        Assert.Equal(SecurityPath + "?status=removed", removed.PathAndQuery);
    }

    #endregion

    #region Sign-in Tests

    [Fact]
    public async Task SignIn_ResponseOfTheAuthenticator_CreatesASessionWithPopUserMfaAndTheMultiFactorAcr()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        await using var factory = new HostApplicationFactory();
        await factory.SeedPublicClientAsync(ClientId, [RedirectUri], CancellationToken.None);
        var client = CreateClient(factory);
        await SeedRegisteredAccountAsync(factory, client, authenticator, CancellationToken.None);
        authenticator.SignCount = 1;

        var sessionCookie = await SignInWithPasskeyAsync(
            client,
            authenticator,
            CancellationToken.None
        );

        var payload = await ReadIdTokenPayloadAsync(client, sessionCookie, CancellationToken.None);
        var amr = payload
            .GetProperty("amr")
            .EnumerateArray()
            .Select(item => item.GetString())
            .ToList();
        Assert.Contains("pwd", amr);
        Assert.Contains("pop", amr);
        Assert.Contains("user", amr);
        Assert.Contains("mfa", amr);
        Assert.Equal(
            "http://schemas.openid.net/pape/policies/2007/06/multi-factor",
            payload.GetProperty("acr").GetString()
        );
    }

    [Fact]
    public async Task SignIn_ReplayedResponse_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        await using var factory = new HostApplicationFactory();
        var client = CreateClient(factory);
        await SeedRegisteredAccountAsync(factory, client, authenticator, CancellationToken.None);
        authenticator.SignCount = 1;
        var (firstPending, firstOptions) = await BeginSignInAsync(client, CancellationToken.None);
        var response = authenticator.CreateAuthenticationResponse(firstOptions, Origin);
        var (_, firstSession) = await PostSignInCodeAsync(
            client,
            firstPending,
            response,
            CancellationToken.None
        );
        Assert.NotNull(firstSession);
        var (secondPending, _) = await BeginSignInAsync(client, CancellationToken.None);

        await AssertSignInRefusedAsync(client, secondPending, response, CancellationToken.None);
    }

    [Fact]
    public async Task SignIn_ResponseForAnotherRelyingParty_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        await using var factory = new HostApplicationFactory();
        var client = CreateClient(factory);
        await SeedRegisteredAccountAsync(factory, client, authenticator, CancellationToken.None);
        authenticator.SignCount = 1;
        var (pendingCookie, options) = await BeginSignInAsync(client, CancellationToken.None);
        var response = authenticator.CreateAuthenticationResponse(
            ChangeRelyingParty(options, "other.example"),
            Origin
        );

        await AssertSignInRefusedAsync(client, pendingCookie, response, CancellationToken.None);
    }

    [Fact]
    public async Task SignIn_AnotherCredential_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        using var other = new WebAuthnTestAuthenticator { SignCount = 1 };
        await using var factory = new HostApplicationFactory();
        var client = CreateClient(factory);
        await SeedRegisteredAccountAsync(factory, client, authenticator, CancellationToken.None);
        var (pendingCookie, options) = await BeginSignInAsync(client, CancellationToken.None);
        var response = other.CreateAuthenticationResponse(options, Origin);

        await AssertSignInRefusedAsync(client, pendingCookie, response, CancellationToken.None);
    }

    [Fact]
    public async Task SignIn_CounterNotAdvanced_IsRefusedAndAuditedWithItsCode()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        var recorder = new RecordingAuditEventHandler();
        await using var factory = new HostApplicationFactory();
        await using var host = factory.WithWebHostBuilder(UseRecorder(recorder));
        var client = CreateClient(host);
        await SeedRegisteredAccountAsync(factory, client, authenticator, CancellationToken.None);
        authenticator.SignCount = 5;
        await SignInWithPasskeyAsync(client, authenticator, CancellationToken.None);
        var (pendingCookie, options) = await BeginSignInAsync(client, CancellationToken.None);
        var response = authenticator.CreateAuthenticationResponse(options, Origin);

        await AssertSignInRefusedAsync(client, pendingCookie, response, CancellationToken.None);

        var audited = recorder
            .Events.Where(candidate => candidate.EventName == "subject.second_factor")
            .Select(candidate => JsonSerializer.Serialize<object>(candidate))
            .ToList();
        Assert.Contains(
            audited,
            text =>
                text.Contains("passkey", StringComparison.Ordinal)
                && text.Contains("signature_counter_not_advanced", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task SignIn_Passkey_RecordsItsLastUse()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        await using var factory = new HostApplicationFactory();
        var client = CreateClient(factory);
        await SeedRegisteredAccountAsync(factory, client, authenticator, CancellationToken.None);
        authenticator.SignCount = 1;

        var sessionCookie = await SignInWithPasskeyAsync(
            client,
            authenticator,
            CancellationToken.None
        );

        var page = await GetPageAsync(client, SecurityPath, sessionCookie, CancellationToken.None);
        Assert.Contains("data-moment=\"last-used\"", page, StringComparison.Ordinal);
    }

    #endregion
}
