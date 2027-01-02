// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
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
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// The account is mailed when an administrator removes a second factor, when a new set of recovery codes is generated
// and when a recovery code signs in, and no mail holds a code or the identifier of a credential (ADR-1566).
public partial class LocalAccountSecondFactorNoticeTests
{
    private const string UserName = "notice-user";
    private const string Password = "notice-user-password-1";
    private const string Email = "notice-user@example.test";
    private const string ReturnUrl = "/foo";
    private const string LoginPath = "/account/login";
    private const string LoginCodePath = "/account/login/code";
    private const string LoginSecondFactorPath = "/account/login/second-factor";
    private const string SecurityPath = "/account/security";
    private const string EnrollPath = "/account/security/enroll";
    private const string EnrollBeginPath = "/account/security/enroll/begin";
    private const string PendingCookieName = "__Host-NCode.Identity.Interactive.PendingSignIn";
    private const string RecoveryCodeKind = "recovery_code";
    private const string RemovedSubject = "A second factor was removed from your account";
    private const string GeneratedSubject = "New recovery codes for your account";
    private const string UsedSubject = "A recovery code was used to sign in to your account";
    private const string TotpCredentialId = "cred-notice-totp";
    private const string OtherCredentialId = "cred-notice-other";
    private const string TotpCredentialName = "Notice phone";
    private const int CodesPerSet = 10;

    private static TimeSpan MailTimeout { get; } = TimeSpan.FromSeconds(15);

    #region Scaffolding

    private static HttpClient CreateClient(HostApplicationFactory factory) =>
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

    // Enrolls an authenticator app with the code of the previous time step, so the code of the current one still
    // completes a sign-in.
    private static async ValueTask EnrollAuthenticatorAsync(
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
        var page = await GetPageAsync(
            client,
            begun.PathAndQuery,
            sessionCookie,
            cancellationToken
        );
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
    }

    [GeneratedRegex("<code id=\"setup-key\">([A-Z2-7 ]+)</code>")]
    private static partial Regex SetupKeyRegex();

    [GeneratedRegex("<li><code>([^<]+)</code></li>")]
    private static partial Regex RecoveryCodeRegex();

    // Seeds the account with its address, and enrolls an authenticator app in a session of its own, which it returns.
    private static async ValueTask<string> SeedAccountWithAuthenticatorAsync(
        StandingClockApplicationFactory factory,
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            Email,
            emailVerified: true,
            cancellationToken
        );
        var sessionCookie = await InteractiveLogin.SignInAsync(
            client,
            UserName,
            Password,
            cancellationToken
        );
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

        var matches = RecoveryCodeRegex().Matches(body);
        var codes = matches.Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(CodesPerSet, codes.Count);
        return codes;
    }

    // Posts the password form of the account, chooses the recovery codes and posts one.
    private static async ValueTask SignInWithRecoveryCodeAsync(
        HttpClient client,
        string code,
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

        using var verified = await InteractiveLogin.PostFormAsync(
            client,
            LoginPath,
            LoginCodePath,
            sessionCookie: null,
            new Dictionary<string, string> { ["code"] = code, ["action"] = "verify" },
            new Dictionary<string, string> { ["Cookie"] = $"{PendingCookieName}={renewed}" },
            cancellationToken
        );
        Assert.Equal(ReturnUrl, ReadLocation(verified).AbsolutePath);
        Assert.NotNull(ReadCookie(verified, InteractiveLogin.SessionCookieName));
    }

    // Waits for the mail of the subject, which the host delivers from a queue.
    private static async ValueTask<CapturedMail> WaitForMailAsync(
        CapturingMailTransport transport,
        string subject,
        CancellationToken cancellationToken
    )
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            var mail = transport.Delivered.FirstOrDefault(candidate =>
                candidate.Subject == subject
            );
            if (mail is not null)
            {
                Assert.Equal(Email, mail.To);
                return mail;
            }

            Assert.True(elapsed.Elapsed < MailTimeout, $"No mail of the subject '{subject}'.");
            await Task.Delay(50, cancellationToken);
        }
    }

    private static PersistedLocalAccountCredential CreateCredential(
        string localAccountId,
        string credentialId,
        string kind,
        string name
    ) =>
        new()
        {
            TenantId = HostApplicationFactory.TenantId,
            LocalAccountId = localAccountId,
            CredentialId = credentialId,
            Kind = kind,
            Name = name,
            CreatedWhen = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            Data = JsonSerializer.SerializeToElement(new { digits = 6 }),
            ConcurrencyToken = Guid.NewGuid().ToString("N"),
        };

    // Seeds an authenticator and a set of recovery codes for the account, in a tenant scope.
    private static async ValueTask SeedCredentialsAsync(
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

        var totp = CreateCredential(localAccountId, TotpCredentialId, "totp", TotpCredentialName);
        var added = await credentialStore.AddAsync(
            totp,
            SecureEncoding.UTF8.GetBytes("notice-secret-text"),
            cancellationToken
        );
        Assert.True(added);
        var other = CreateCredential(localAccountId, OtherCredentialId, "recovery_codes", "Codes");
        added = await credentialStore.AddAsync(
            other,
            ReadOnlyMemory<byte>.Empty,
            cancellationToken
        );
        Assert.True(added);
        await storeManager.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region Removal Tests

    [Fact]
    public async Task Administrator_RemovesAFactor_MailsTheAccount()
    {
        var transport = new CapturingMailTransport();
        await using var factory = new AdministratorApplicationFactory(transport);
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            Email,
            emailVerified: true,
            CancellationToken.None
        );
        await SeedCredentialsAsync(factory, localAccountId, CancellationToken.None);
        using var administrator = await factory.CreateAdministratorClientAsync(
            CancellationToken.None
        );
        var accountsPath = await factory.GetLocalAccountsPathAsync(CancellationToken.None);

        using var response = await administrator.DeleteAsync(
            $"{accountsPath}/{localAccountId}/second-factors/{TotpCredentialId}"
        );

        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, responseBody);
        var mail = await WaitForMailAsync(transport, RemovedSubject, CancellationToken.None);
        Assert.DoesNotContain(TotpCredentialId, mail.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherCredentialId, mail.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain(TotpCredentialName, mail.TextBody, StringComparison.Ordinal);
    }

    #endregion

    #region Recovery Code Tests

    [Fact]
    public async Task RecoveryCodes_Generated_MailsTheAccount()
    {
        var transport = new CapturingMailTransport();
        await using var factory = new StandingClockApplicationFactory(transport);
        var client = CreateClient(factory);
        var sessionCookie = await SeedAccountWithAuthenticatorAsync(
            factory,
            client,
            CancellationToken.None
        );

        var codes = await GenerateAsync(client, sessionCookie, CancellationToken.None);

        var mail = await WaitForMailAsync(transport, GeneratedSubject, CancellationToken.None);
        foreach (var code in codes)
        {
            Assert.DoesNotContain(code, mail.TextBody, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RecoveryCode_SignsIn_MailsTheAccountWithTheCodesLeft()
    {
        var transport = new CapturingMailTransport();
        await using var factory = new StandingClockApplicationFactory(transport);
        var client = CreateClient(factory);
        var sessionCookie = await SeedAccountWithAuthenticatorAsync(
            factory,
            client,
            CancellationToken.None
        );
        var codes = await GenerateAsync(client, sessionCookie, CancellationToken.None);

        await SignInWithRecoveryCodeAsync(client, codes[0], CancellationToken.None);

        var mail = await WaitForMailAsync(transport, UsedSubject, CancellationToken.None);
        Assert.Contains("9 codes are left", mail.TextBody, StringComparison.Ordinal);
        foreach (var code in codes)
        {
            Assert.DoesNotContain(code, mail.TextBody, StringComparison.Ordinal);
        }
    }

    #endregion

    // A host whose mail transport records what the host delivers.
    private sealed class AdministratorApplicationFactory(CapturingMailTransport transport)
        : BootstrapAdminApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(serviceCollection =>
                serviceCollection.Replace(ServiceDescriptor.Singleton<IMailTransport>(transport))
            );
        }
    }

    // A host whose clock stands still, so a code is judged in the time step it was computed in, and whose mail
    // transport records what the host delivers.
    private sealed class StandingClockApplicationFactory(CapturingMailTransport transport)
        : HostApplicationFactory
    {
        public ShiftedTimeProvider Clock { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(serviceCollection =>
            {
                serviceCollection.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock));
                serviceCollection.Replace(ServiceDescriptor.Singleton<IMailTransport>(transport));
            });
        }
    }
}
