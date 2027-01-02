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

// A signed-in end user registers a passkey from the security page, sees it listed, renames it and removes it again
// (ADR-1566 and ADR-1568).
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
        var page = await GetPageAsync(client, location.PathAndQuery, sessionCookie, cancellationToken);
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
        var (location, options) = await BeginEnrollmentAsync(client, sessionCookie, cancellationToken);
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

    private static async ValueTask<IReadOnlyList<PersistedLocalAccountCredential>> GetCredentialsAsync(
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

        await AssertRefusedAsync(authenticator, rpIdOverride: "other.example", CancellationToken.None);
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

        await RegisterAsync(client, authenticator, sessionCookie, "My passkey", CancellationToken.None);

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

        Assert.DoesNotContain("status=enrolled", refused.Query, StringComparison.Ordinal);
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
        await RegisterAsync(client, authenticator, sessionCookie, "My passkey", CancellationToken.None);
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
        await RegisterAsync(client, authenticator, sessionCookie, "My passkey", CancellationToken.None);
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
        await RegisterAsync(client, authenticator, sessionCookie, "My passkey", CancellationToken.None);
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

    #endregion
}
