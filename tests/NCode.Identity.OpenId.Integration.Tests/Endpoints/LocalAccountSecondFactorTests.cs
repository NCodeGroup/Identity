// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.Events;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Management.Auditing;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// An administrator lists an account's second factors as metadata only and removes them one at a time or all at once,
// which ends the account's sessions and is audited without a name, a secret or a credential's data (ADR-1566).
public class LocalAccountSecondFactorTests
{
    private const string UserName = "second-factor-user";
    private const string Password = "second-factor-password";
    private const string RedirectUri = "https://client.example/callback";
    private const string SecretText = "second-factor-secret-text";
    private const string TotpCredentialId = "cred-totp";
    private const string OtherCredentialId = "cred-other";

    #region Scaffolding

    private static HttpClient CreateClient(HostApplicationFactory factory) =>
        factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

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

    // Seeds a credential with a secret and a credential without one for the account, in a tenant scope.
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

        var added = await credentialStore.AddAsync(
            CreateCredential(localAccountId, TotpCredentialId, "totp", "Phone"),
            SecureEncoding.UTF8.GetBytes(SecretText),
            cancellationToken
        );
        Assert.True(added);
        added = await credentialStore.AddAsync(
            CreateCredential(localAccountId, OtherCredentialId, "recovery_codes", "Codes"),
            ReadOnlyMemory<byte>.Empty,
            cancellationToken
        );
        Assert.True(added);
        await storeManager.SaveChangesAsync(cancellationToken);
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

    // Signs in, authorizes and redeems the code for the refresh token of the new session.
    private static async ValueTask<string> IssueRefreshTokenAsync(
        HttpClient client,
        string clientId,
        CancellationToken cancellationToken
    )
    {
        var sessionCookie = await InteractiveLogin.SignInAsync(
            client,
            UserName,
            Password,
            cancellationToken
        );

        var query =
            $"?client_id={Uri.EscapeDataString(clientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}"
            + "&response_type=code"
            + "&scope="
            + Uri.EscapeDataString("openid offline_access")
            + "&state=abc123"
            + "&prompt=none"
            + TestPkce.QueryParameters;
        using var authorize = new HttpRequestMessage(HttpMethod.Get, "/oauth2/authorize" + query);
        authorize.Headers.Add("Cookie", $"{InteractiveLogin.SessionCookieName}={sessionCookie}");
        using var authorizeResponse = await client.SendAsync(authorize, cancellationToken);
        var location = authorizeResponse.Headers.Location;
        Assert.NotNull(location);
        var code = HttpUtility.ParseQueryString(location.Query)["code"];
        Assert.False(string.IsNullOrEmpty(code));

        var (statusCode, body) = await PostTokenAsync(
            client,
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = clientId,
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["code_verifier"] = TestPkce.CodeVerifier,
            },
            cancellationToken
        );
        Assert.True(statusCode == HttpStatusCode.OK, body.ToString());
        var refreshToken = body.GetProperty("refresh_token").GetString();
        Assert.False(string.IsNullOrEmpty(refreshToken), body.ToString());
        return refreshToken;
    }

    private static async ValueTask<(HttpStatusCode StatusCode, JsonElement Body)> PostTokenAsync(
        HttpClient client,
        Dictionary<string, string> form,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/oauth2/token")
        {
            Content = new FormUrlEncodedContent(form),
        };
        using var response = await client.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        return (response.StatusCode, JsonElement.Parse(responseBody));
    }

    private static ValueTask<(HttpStatusCode StatusCode, JsonElement Body)> RefreshAsync(
        HttpClient client,
        string clientId,
        string refreshToken,
        CancellationToken cancellationToken
    ) =>
        PostTokenAsync(
            client,
            new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = clientId,
                ["refresh_token"] = refreshToken,
            },
            cancellationToken
        );

    #endregion

    #region List Tests

    [Fact]
    public async Task ListSecondFactors_Account_ListsBothWithoutSecrets()
    {
        var recorder = new RecordingAuditEventHandler();
        await using var factory = new SecondFactorApplicationFactory(recorder);
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        await SeedCredentialsAsync(factory, localAccountId, CancellationToken.None);
        using var administrator = await factory.CreateAdministratorClientAsync(
            CancellationToken.None
        );
        var accountsPath = await factory.GetLocalAccountsPathAsync(CancellationToken.None);

        using var response = await administrator.GetAsync(
            $"{accountsPath}/{localAccountId}/second-factors"
        );

        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, responseBody);
        Assert.DoesNotContain("\"data\"", responseBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", responseBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(SecretText, responseBody, StringComparison.Ordinal);
        var items = JsonElement.Parse(responseBody).GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());
        var credentialIds = items
            .EnumerateArray()
            .Select(item => item.GetProperty("credentialId").GetString())
            .ToHashSet();
        Assert.Contains(TotpCredentialId, credentialIds);
        Assert.Contains(OtherCredentialId, credentialIds);
    }

    #endregion

    #region Remove Tests

    [Fact]
    public async Task RemoveSecondFactor_One_LeavesTheOtherEndsTheSessionAndAudits()
    {
        const string clientId = "it-second-factor-remove";
        var recorder = new RecordingAuditEventHandler();
        await using var factory = new SecondFactorApplicationFactory(recorder);
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        await factory.SeedPublicClientAsync(clientId, [RedirectUri], CancellationToken.None);

        // The sign-in comes first, because an account that holds an authenticator is asked for its code.
        var client = CreateClient(factory);
        var refreshToken = await IssueRefreshTokenAsync(client, clientId, CancellationToken.None);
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
        var remaining = await GetCredentialsAsync(factory, localAccountId, CancellationToken.None);
        var left = Assert.Single(remaining);
        Assert.Equal(OtherCredentialId, left.CredentialId);

        var (statusCode, body) = await RefreshAsync(
            client,
            clientId,
            refreshToken,
            CancellationToken.None
        );
        Assert.Equal(HttpStatusCode.BadRequest, statusCode);
        Assert.Equal("invalid_grant", body.GetProperty("error").GetString());

        var change = Assert.Single(
            recorder.Events.OfType<LocalAccountChangedAuditEvent>(),
            candidate =>
                candidate.ChangeType == ResourceChangeTypes.Updated
                && candidate.ResourceId == localAccountId
                && candidate.ResourceValues?.ToString().Contains("removedSecondFactors") == true
        );
        Assert.Equal("local_account", change.ResourceType);
        var resourceValues = Assert.NotNull(change.ResourceValues);
        var values = resourceValues.ToString();
        Assert.Contains(TotpCredentialId, values, StringComparison.Ordinal);
        Assert.DoesNotContain("Phone", values, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretText, values, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemoveSecondFactors_All_LeavesNone()
    {
        var recorder = new RecordingAuditEventHandler();
        await using var factory = new SecondFactorApplicationFactory(recorder);
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        await SeedCredentialsAsync(factory, localAccountId, CancellationToken.None);
        using var administrator = await factory.CreateAdministratorClientAsync(
            CancellationToken.None
        );
        var accountsPath = await factory.GetLocalAccountsPathAsync(CancellationToken.None);

        using var response = await administrator.DeleteAsync(
            $"{accountsPath}/{localAccountId}/second-factors"
        );

        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, responseBody);
        var remaining = await GetCredentialsAsync(factory, localAccountId, CancellationToken.None);
        Assert.Empty(remaining);

        using var listResponse = await administrator.GetAsync(
            $"{accountsPath}/{localAccountId}/second-factors"
        );
        var listBody = await listResponse.Content.ReadAsStringAsync();
        Assert.True(listResponse.StatusCode == HttpStatusCode.OK, listBody);
        Assert.Equal(0, JsonElement.Parse(listBody).GetProperty("items").GetArrayLength());
    }

    #endregion

    #region Authority Tests

    [Fact]
    public async Task SecondFactorRoutes_CallerWithoutAuthority_GetForbidden()
    {
        const string clientId = "it-second-factor-caller";
        const string callerName = "second-factor-caller";
        const string callerPassword = "second-factor-caller-password";
        var recorder = new RecordingAuditEventHandler();
        await using var factory = new SecondFactorApplicationFactory(recorder);
        var localAccountId = await factory.SeedLocalAccountAsync(
            UserName,
            Password,
            CancellationToken.None
        );
        await factory.SeedLocalAccountAsync(callerName, callerPassword, CancellationToken.None);
        await factory.SeedPublicClientAsync(clientId, [RedirectUri], CancellationToken.None);
        await SeedCredentialsAsync(factory, localAccountId, CancellationToken.None);
        var accountsPath = await factory.GetLocalAccountsPathAsync(CancellationToken.None);
        using var caller = await factory.CreateManagementUserClientAsync(
            clientId,
            RedirectUri,
            callerName,
            callerPassword,
            "openid read:clients",
            CancellationToken.None
        );

        foreach (var accountId in new[] { localAccountId, "made-up-account" })
        {
            using var list = await caller.GetAsync($"{accountsPath}/{accountId}/second-factors");
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);

            using var removeOne = await caller.DeleteAsync(
                $"{accountsPath}/{accountId}/second-factors/{TotpCredentialId}"
            );
            Assert.Equal(HttpStatusCode.Forbidden, removeOne.StatusCode);

            using var removeAll = await caller.DeleteAsync(
                $"{accountsPath}/{accountId}/second-factors"
            );
            Assert.Equal(HttpStatusCode.Forbidden, removeAll.StatusCode);
        }

        var remaining = await GetCredentialsAsync(factory, localAccountId, CancellationToken.None);
        Assert.Equal(2, remaining.Count);
    }

    #endregion

    #region Types

    /// <summary>
    /// A factory with the bootstrap administrator and an audit recorder registered.
    /// </summary>
    private sealed class SecondFactorApplicationFactory(RecordingAuditEventHandler recorder)
        : BootstrapAdminApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureServices(serviceCollection =>
                serviceCollection.AddSingleton<IEventHandler<IAuditEvent>>(recorder)
            );
        }
    }

    #endregion
}
