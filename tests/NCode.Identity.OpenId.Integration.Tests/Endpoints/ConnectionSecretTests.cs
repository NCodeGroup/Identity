// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Management.Auditing;
using NCode.Identity.OpenId.Persistence.EntityFramework;
using NCode.Identity.OpenId.Persistence.EntityFramework.Core.Entities;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Secrets.Persistence.Protection;
using NCode.Secrets.Keys;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// A connection keeps the credentials it presents to its provider protected under its tenant's master key: they are
// written through the management API, never read back, rotated with an overlap, and used in their active window alone
// (ADR-1563).
public class ConnectionSecretTests
{
    private const string TenantId = "acme-dev";
    private const string TargetTenantId = "acme-prod";
    private const string ConnectionName = "corp";
    private const string FirstValue = "first-value-the-provider-issued";
    private const string SecondValue = "second-value-the-provider-issued";
    private const string SourceIssuer = "https://dev.idp.example.test";
    private const string TargetIssuer = "https://prod.idp.example.test";
    private const string NoCredentialDetail =
        "The connection's strategy presents no credential or is not registered.";
    private const string NotFoundDetail = "The resource does not exist.";

    #region Shared Secret Tests

    [Fact]
    public async Task SharedSecret_FromCreationToRemoval_IsPresentedAndNeverRevealed()
    {
        await using var factory = new UpstreamConnectionApplicationFactory();
        using var administrator = await ArrangeAsync(factory, CancellationToken.None);
        var connectionId = await CreateConnectionAsync(
            administrator,
            TenantId,
            SourceIssuer,
            CancellationToken.None
        );
        var path = SecretsPath(TenantId, connectionId);
        var bodies = new List<string>();

        var first = await SendAsync(
            administrator,
            HttpMethod.Post,
            $"{path}/shared",
            new { value = FirstValue, expiresWhen = DateTimeOffset.UtcNow.AddDays(30) },
            HttpStatusCode.Created,
            bodies,
            CancellationToken.None
        );
        var firstId = GetSecretId(first);
        Assert.False(first.GetProperty("isVerifier").GetBoolean());
        await AssertPresentedAsync(factory, connectionId, [FirstValue], CancellationToken.None);

        // The replacement is presented as soon as it is stored, and the rotated one stays beside it.
        var second = await SendAsync(
            administrator,
            HttpMethod.Post,
            $"{path}/{firstId}/rotate",
            new
            {
                value = SecondValue,
                expiresWhen = DateTimeOffset.UtcNow.AddDays(10),
                rotatedExpiresWhen = DateTimeOffset.UtcNow.AddDays(1),
            },
            HttpStatusCode.Created,
            bodies,
            CancellationToken.None
        );
        var secondId = GetSecretId(second);
        await AssertPresentedAsync(
            factory,
            connectionId,
            [SecondValue, FirstValue],
            CancellationToken.None
        );

        var list = await SendAsync(
            administrator,
            HttpMethod.Get,
            path,
            body: null,
            HttpStatusCode.OK,
            bodies,
            CancellationToken.None
        );
        Assert.Equal(2, list.GetProperty("secrets").GetArrayLength());
        await SendAsync(
            administrator,
            HttpMethod.Get,
            $"{path}/{secondId}",
            body: null,
            HttpStatusCode.OK,
            bodies,
            CancellationToken.None
        );
        var noPublicKey = await SendAsync(
            administrator,
            HttpMethod.Get,
            $"{path}/{secondId}/public-key",
            body: null,
            HttpStatusCode.NotFound,
            bodies,
            CancellationToken.None
        );
        AssertRefusal(NotFoundDetail, noPublicKey);

        // A secret outside its window is presented no more, from the next use on.
        await SendAsync(
            administrator,
            HttpMethod.Put,
            $"{path}/{secondId}",
            new { expiresWhen = DateTimeOffset.UtcNow.AddMilliseconds(-1) },
            HttpStatusCode.NoContent,
            bodies,
            CancellationToken.None
        );
        await AssertPresentedAsync(factory, connectionId, [FirstValue], CancellationToken.None);

        await SendAsync(
            administrator,
            HttpMethod.Delete,
            $"{path}/{firstId}",
            body: null,
            HttpStatusCode.NoContent,
            bodies,
            CancellationToken.None
        );
        await AssertPresentedAsync(factory, connectionId, [], CancellationToken.None);

        Assert.All(bodies, AssertRevealsNoValue);
        var records = factory.Logs.GetSnapshot().Select(record => record.ToString());
        Assert.NotEmpty(records);
        Assert.All(records, AssertRevealsNoValue);
        var audited = factory
            .AuditEvents.Events.OfType<ConnectionSecretChangedAuditEvent>()
            .ToList();
        Assert.Equal(
            [
                (firstId, ResourceChangeTypes.Created),
                (secondId, ResourceChangeTypes.Created),
                (firstId, ResourceChangeTypes.Updated),
                (secondId, ResourceChangeTypes.Updated),
                (firstId, ResourceChangeTypes.Deleted),
            ],
            audited.Select(auditEvent => (auditEvent.ResourceId, auditEvent.ChangeType))
        );
        Assert.All(
            audited,
            auditEvent => AssertRevealsNoValue(JsonSerializer.Serialize<object>(auditEvent))
        );
    }

    [Theory]
    [InlineData("", "The shared secret must have 1 to 4096 characters.")]
    [InlineData(
        "caf\u00e9",
        "The shared secret must hold only printable ASCII characters and spaces."
    )]
    public async Task PostSharedSecret_WhenTheValueIsRefused_AnswersBadRequestWithoutIt(
        string value,
        string detail
    )
    {
        await using var factory = new UpstreamConnectionApplicationFactory();
        using var administrator = await ArrangeAsync(factory, CancellationToken.None);
        var connectionId = await CreateConnectionAsync(
            administrator,
            TenantId,
            SourceIssuer,
            CancellationToken.None
        );
        var bodies = new List<string>();

        var problem = await SendAsync(
            administrator,
            HttpMethod.Post,
            $"{SecretsPath(TenantId, connectionId)}/shared",
            new { value, expiresWhen = DateTimeOffset.UtcNow.AddDays(30) },
            HttpStatusCode.BadRequest,
            bodies,
            CancellationToken.None
        );

        AssertRefusal(detail, problem);
        Assert.All(bodies, body => Assert.DoesNotContain("caf", body));
    }

    #endregion

    #region Key Pair Tests

    [Fact]
    public async Task KeyPair_WhenRotated_KeepsItsKindAndActivatesOnlyWhenTheRequestNames()
    {
        await using var factory = new UpstreamConnectionApplicationFactory();
        using var administrator = await ArrangeAsync(factory, CancellationToken.None);
        var connectionId = await CreateConnectionAsync(
            administrator,
            TenantId,
            SourceIssuer,
            CancellationToken.None
        );
        var path = SecretsPath(TenantId, connectionId);
        var bodies = new List<string>();

        var first = await SendAsync(
            administrator,
            HttpMethod.Post,
            path,
            new
            {
                secretType = "ecc",
                keySizeBits = 256,
                curve = "P-256",
                use = "sig",
                algorithm = "ES256",
                expiresWhen = DateTimeOffset.UtcNow.AddDays(30),
            },
            HttpStatusCode.Created,
            bodies,
            CancellationToken.None
        );
        var firstId = GetSecretId(first);
        var publicKey = await SendAsync(
            administrator,
            HttpMethod.Get,
            $"{path}/{firstId}/public-key",
            body: null,
            HttpStatusCode.OK,
            bodies,
            CancellationToken.None
        );
        var jwk = publicKey.GetProperty("jwk");
        Assert.Equal("P-256", jwk.GetProperty("crv").GetString());
        Assert.False(jwk.TryGetProperty("d", out _));

        var second = await SendAsync(
            administrator,
            HttpMethod.Post,
            $"{path}/{firstId}/rotate",
            new
            {
                expiresWhen = DateTimeOffset.UtcNow.AddDays(60),
                activatesWhen = DateTimeOffset.UtcNow.AddDays(2),
            },
            HttpStatusCode.Created,
            bodies,
            CancellationToken.None
        );
        Assert.Equal("ecc", second.GetProperty("secretType").GetString());
        Assert.Equal("sig", second.GetProperty("use").GetString());
        Assert.Equal("ES256", second.GetProperty("algorithm").GetString());

        // The provider does not know the replacement's public key yet, so the connection still signs with the first.
        var signingKeyIds = await UseCredentialsAsync(
            factory,
            TenantId,
            connectionId,
            credentials => credentials.Keys.Select(key => key.KeyId).ToList(),
            CancellationToken.None
        );
        Assert.Equal([firstId], signingKeyIds);
        Assert.All(bodies, body => Assert.DoesNotContain("secretMaterial", body));
    }

    #endregion

    #region Refusal Tests

    [Fact]
    public async Task PostSecret_WhenTheStrategyPresentsNoCredential_ReturnsConflict()
    {
        await using var factory = new UpstreamConnectionApplicationFactory();
        using var administrator = await ArrangeAsync(factory, CancellationToken.None);
        var connections = await SendAsync(
            administrator,
            HttpMethod.Get,
            $"/api/tenants/{TenantId}/connections",
            body: null,
            HttpStatusCode.OK,
            bodies: null,
            CancellationToken.None
        );
        var localConnectionId = connections
            .GetProperty("items")
            .EnumerateArray()
            .Single(connection => connection.GetProperty("name").GetString() == "local")
            .GetProperty("connectionId")
            .GetString();
        Assert.NotNull(localConnectionId);
        var path = SecretsPath(TenantId, localConnectionId);
        var expiresWhen = DateTimeOffset.UtcNow.AddDays(30);

        var sharedProblem = await SendAsync(
            administrator,
            HttpMethod.Post,
            $"{path}/shared",
            new { value = FirstValue, expiresWhen },
            HttpStatusCode.Conflict,
            bodies: null,
            CancellationToken.None
        );
        AssertRefusal(NoCredentialDetail, sharedProblem);
        var keyPairProblem = await SendAsync(
            administrator,
            HttpMethod.Post,
            path,
            new
            {
                secretType = "ecc",
                keySizeBits = 256,
                curve = "P-256",
                use = "sig",
                algorithm = "ES256",
                expiresWhen,
            },
            HttpStatusCode.Conflict,
            bodies: null,
            CancellationToken.None
        );
        AssertRefusal(NoCredentialDetail, keyPairProblem);
        var list = await SendAsync(
            administrator,
            HttpMethod.Get,
            path,
            body: null,
            HttpStatusCode.OK,
            bodies: null,
            CancellationToken.None
        );
        Assert.Empty(list.GetProperty("secrets").EnumerateArray());
    }

    [Fact]
    public async Task PatchConnection_WhenItHoldsASharedSecret_RefusesAnotherIssuerUntilItIsDeleted()
    {
        await using var factory = new UpstreamConnectionApplicationFactory();
        using var administrator = await ArrangeAsync(factory, CancellationToken.None);
        var connectionId = await CreateConnectionAsync(
            administrator,
            TenantId,
            SourceIssuer,
            CancellationToken.None
        );
        var secretId = await CreateSharedSecretAsync(
            administrator,
            TenantId,
            connectionId,
            FirstValue,
            CancellationToken.None
        );

        var problem = await PatchOptionsAsync(
            administrator,
            connectionId,
            new { issuer = TargetIssuer, client_id = "client-1" },
            HttpStatusCode.Conflict,
            CancellationToken.None
        );
        AssertRefusal(
            "The connection's 'issuer' cannot change while the connection holds a shared secret, which goes only to the provider that issued it. Delete the shared secret first.",
            problem
        );
        await PatchOptionsAsync(
            administrator,
            connectionId,
            new { issuer = SourceIssuer, client_id = "another-client" },
            HttpStatusCode.OK,
            CancellationToken.None
        );
        await SendAsync(
            administrator,
            HttpMethod.Delete,
            $"{SecretsPath(TenantId, connectionId)}/{secretId}",
            body: null,
            HttpStatusCode.NoContent,
            bodies: null,
            CancellationToken.None
        );
        await PatchOptionsAsync(
            administrator,
            connectionId,
            new { issuer = TargetIssuer, client_id = "client-1" },
            HttpStatusCode.OK,
            CancellationToken.None
        );
    }

    #endregion

    #region Lifecycle Tests

    [Fact]
    public async Task Rewrap_AfterARekey_ProtectsTheCredentialUnderTheActiveKey()
    {
        await using var factory = new UpstreamConnectionApplicationFactory();
        using var administrator = await ArrangeAsync(factory, CancellationToken.None);
        var connectionId = await CreateConnectionAsync(
            administrator,
            TenantId,
            SourceIssuer,
            CancellationToken.None
        );
        await CreateSharedSecretAsync(
            administrator,
            TenantId,
            connectionId,
            FirstValue,
            CancellationToken.None
        );
        var rekey = await SendAsync(
            administrator,
            HttpMethod.Post,
            $"/api/tenants/{TenantId}/encryption-keys/rekey",
            body: null,
            HttpStatusCode.OK,
            bodies: null,
            CancellationToken.None
        );
        var activeKeyId = rekey.GetProperty("activeKey").GetProperty("keyId").GetGuid();

        using var scope = factory.Services.CreateScope();
        var rewrapped = await scope
            .ServiceProvider.GetRequiredService<IMasterKeyManager>()
            .RewrapAsync(SecretOwner.ForTenant(TenantId), CancellationToken.None);

        Assert.Equal(0, rewrapped.Failed);
        var secrets = await ReadSecretsAsync(factory, connectionId, CancellationToken.None);
        var stored = Assert.Single(secrets);
        var protectorProvider =
            scope.ServiceProvider.GetRequiredService<ISecretProtectorProvider>();
        Assert.True(protectorProvider.TryReadMasterKeyId(stored.EncodedValue, out var storedKeyId));
        Assert.Equal(activeKeyId, storedKeyId);
        await AssertPresentedAsync(factory, connectionId, [FirstValue], CancellationToken.None);
    }

    [Fact]
    public async Task DeleteConnection_WhenItHoldsACredential_RemovesBoth()
    {
        await using var factory = new UpstreamConnectionApplicationFactory();
        using var administrator = await ArrangeAsync(factory, CancellationToken.None);
        var connectionId = await CreateConnectionAsync(
            administrator,
            TenantId,
            SourceIssuer,
            CancellationToken.None
        );
        await CreateSharedSecretAsync(
            administrator,
            TenantId,
            connectionId,
            FirstValue,
            CancellationToken.None
        );
        Assert.Equal(1, await CountSecretRowsAsync(factory, CancellationToken.None));

        await SendAsync(
            administrator,
            HttpMethod.Delete,
            $"/api/tenants/{TenantId}/connections/{connectionId}",
            body: null,
            HttpStatusCode.NoContent,
            bodies: null,
            CancellationToken.None
        );

        var problem = await SendAsync(
            administrator,
            HttpMethod.Get,
            SecretsPath(TenantId, connectionId),
            body: null,
            HttpStatusCode.NotFound,
            bodies: null,
            CancellationToken.None
        );
        AssertRefusal(NotFoundDetail, problem);
        Assert.Equal(0, await CountSecretRowsAsync(factory, CancellationToken.None));
    }

    #endregion

    #region Promotion Tests

    [Fact]
    public async Task PromoteTenant_CopiesNoCredentialAndKeepsTheTargetsRegistration()
    {
        await using var factory = new UpstreamConnectionApplicationFactory();
        using var administrator = await ArrangeAsync(factory, CancellationToken.None);
        await CreateTenantAsync(administrator, TargetTenantId, CancellationToken.None);
        var sourceId = await CreateConnectionAsync(
            administrator,
            TenantId,
            SourceIssuer,
            CancellationToken.None
        );
        await CreateSharedSecretAsync(
            administrator,
            TenantId,
            sourceId,
            FirstValue,
            CancellationToken.None
        );

        // The created connection waits for its own registration and credential, disabled.
        var created = await PromoteAsync(administrator, CancellationToken.None);
        Assert.True(HasCredentialNote(created), created.ToString());
        var target = await GetTargetConnectionAsync(administrator, CancellationToken.None);
        Assert.False(target.GetProperty("isEnabled").GetBoolean());
        var targetId = target.GetProperty("connectionId").GetString();
        Assert.NotNull(targetId);
        var secrets = await SendAsync(
            administrator,
            HttpMethod.Get,
            SecretsPath(TargetTenantId, targetId),
            body: null,
            HttpStatusCode.OK,
            bodies: null,
            CancellationToken.None
        );
        Assert.Empty(secrets.GetProperty("secrets").EnumerateArray());

        // The operator completes it with the target's registration.
        await PatchAsync(
            administrator,
            TargetTenantId,
            targetId,
            new
            {
                op = "replace",
                path = "/options",
                value = new { issuer = TargetIssuer, client_id = "client-2" },
            },
            HttpStatusCode.OK,
            CancellationToken.None
        );
        await CreateSharedSecretAsync(
            administrator,
            TargetTenantId,
            targetId,
            SecondValue,
            CancellationToken.None
        );
        await PatchAsync(
            administrator,
            TargetTenantId,
            targetId,
            new
            {
                op = "replace",
                path = "/isEnabled",
                value = true,
            },
            HttpStatusCode.OK,
            CancellationToken.None
        );
        await PatchOptionsAsync(
            administrator,
            sourceId,
            new
            {
                issuer = SourceIssuer,
                client_id = "client-1",
                scopes = "openid email",
            },
            HttpStatusCode.OK,
            CancellationToken.None
        );

        // Promoting again brings the source's other options and leaves the registration and the credential.
        var updated = await PromoteAsync(administrator, CancellationToken.None);
        Assert.False(HasCredentialNote(updated), updated.ToString());
        target = await GetTargetConnectionAsync(administrator, CancellationToken.None);
        Assert.True(target.GetProperty("isEnabled").GetBoolean());
        var options = target.GetProperty("options");
        Assert.Equal(TargetIssuer, options.GetProperty("issuer").GetString());
        Assert.Equal("client-2", options.GetProperty("client_id").GetString());
        Assert.Equal("openid email", options.GetProperty("scopes").GetString());
        var presented = await UseCredentialsAsync(
            factory,
            TargetTenantId,
            targetId,
            ReadValues,
            CancellationToken.None
        );
        Assert.Equal([SecondValue], presented);
    }

    #endregion

    #region Scaffolding

    private static string SecretsPath(string tenantId, string connectionId) =>
        $"/api/tenants/{tenantId}/connections/{connectionId}/secrets";

    private static string GetSecretId(JsonElement secret) =>
        secret.GetProperty("secretId").GetString()
        ?? throw new InvalidOperationException("The response has no secretId.");

    private static void AssertRevealsNoValue(string? text)
    {
        Assert.NotNull(text);
        Assert.DoesNotContain(FirstValue, text);
        Assert.DoesNotContain(SecondValue, text);
    }

    // The detail tells which check refused the request, and no part of the answer holds a value.
    private static void AssertRefusal(string detail, JsonElement problem)
    {
        Assert.Equal(detail, problem.GetProperty("detail").GetString());
        AssertRevealsNoValue(problem.GetRawText());
    }

    private static async ValueTask<HttpClient> ArrangeAsync(
        UpstreamConnectionApplicationFactory factory,
        CancellationToken cancellationToken
    )
    {
        var administrator = await factory.CreateAdministratorClientAsync(cancellationToken);
        await CreateTenantAsync(administrator, TenantId, cancellationToken);
        return administrator;
    }

    // Sends a request, asserts its status, and that no cache stores an answer of the secrets routes.
    private static async ValueTask<JsonElement> SendAsync(
        HttpClient administrator,
        HttpMethod method,
        string path,
        object? body,
        HttpStatusCode expected,
        List<string>? bodies,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType());
        }

        using var response = await administrator.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == expected, $"{method} {path}: {text}");
        if (path.Contains("/secrets", StringComparison.Ordinal))
        {
            NoStoreAssert.IsNoStore(response);
        }

        bodies?.Add(text);
        return text.Length == 0 ? default : JsonElement.Parse(text);
    }

    private static async ValueTask<JsonElement> PatchAsync(
        HttpClient administrator,
        string tenantId,
        string connectionId,
        object operation,
        HttpStatusCode expected,
        CancellationToken cancellationToken
    )
    {
        using var content = new StringContent(
            JsonSerializer.Serialize(new[] { operation }),
            SecureEncoding.UTF8,
            "application/json-patch+json"
        );
        using var response = await administrator.PatchAsync(
            $"/api/tenants/{tenantId}/connections/{connectionId}",
            content,
            cancellationToken
        );
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == expected, text);
        return JsonElement.Parse(text);
    }

    private static ValueTask<JsonElement> PatchOptionsAsync(
        HttpClient administrator,
        string connectionId,
        object options,
        HttpStatusCode expected,
        CancellationToken cancellationToken
    ) =>
        PatchAsync(
            administrator,
            TenantId,
            connectionId,
            new
            {
                op = "replace",
                path = "/options",
                value = options,
            },
            expected,
            cancellationToken
        );

    private static async ValueTask CreateTenantAsync(
        HttpClient administrator,
        string tenantId,
        CancellationToken cancellationToken
    ) =>
        await SendAsync(
            administrator,
            HttpMethod.Post,
            $"/api/teams/{HostApplicationFactory.TeamId}/tenants",
            new
            {
                tenantId,
                displayName = tenantId,
                isDisabled = false,
                settings = new { },
            },
            HttpStatusCode.Created,
            bodies: null,
            cancellationToken
        );

    private static async ValueTask<string> CreateConnectionAsync(
        HttpClient administrator,
        string tenantId,
        string issuer,
        CancellationToken cancellationToken
    )
    {
        var created = await SendAsync(
            administrator,
            HttpMethod.Post,
            $"/api/tenants/{tenantId}/connections",
            new
            {
                name = ConnectionName,
                displayName = "Corporate",
                strategy = UpstreamConnectionStrategy.StrategyName,
                options = new { issuer, client_id = "client-1" },
            },
            HttpStatusCode.Created,
            bodies: null,
            cancellationToken
        );
        return created.GetProperty("connectionId").GetString()
            ?? throw new InvalidOperationException("The response has no connectionId.");
    }

    private static async ValueTask<string> CreateSharedSecretAsync(
        HttpClient administrator,
        string tenantId,
        string connectionId,
        string value,
        CancellationToken cancellationToken
    )
    {
        var created = await SendAsync(
            administrator,
            HttpMethod.Post,
            $"{SecretsPath(tenantId, connectionId)}/shared",
            new { value, expiresWhen = DateTimeOffset.UtcNow.AddDays(30) },
            HttpStatusCode.Created,
            bodies: null,
            cancellationToken
        );
        return GetSecretId(created);
    }

    private static ValueTask<JsonElement> PromoteAsync(
        HttpClient administrator,
        CancellationToken cancellationToken
    ) =>
        SendAsync(
            administrator,
            HttpMethod.Post,
            $"/api/tenants/{TargetTenantId}/promotions",
            new { sourceTenantId = TenantId, environmentSettings = Array.Empty<object>() },
            HttpStatusCode.OK,
            bodies: null,
            cancellationToken
        );

    private static bool HasCredentialNote(JsonElement report) =>
        report
            .GetProperty("notes")
            .EnumerateArray()
            .Any(note =>
                note.GetProperty("code").GetString() == "credential_required"
                && note.GetProperty("resourceId").GetString() == ConnectionName
            );

    private static async ValueTask<JsonElement> GetTargetConnectionAsync(
        HttpClient administrator,
        CancellationToken cancellationToken
    )
    {
        var connections = await SendAsync(
            administrator,
            HttpMethod.Get,
            $"/api/tenants/{TargetTenantId}/connections",
            body: null,
            HttpStatusCode.OK,
            bodies: null,
            cancellationToken
        );
        return connections
            .GetProperty("items")
            .EnumerateArray()
            .Single(connection => connection.GetProperty("name").GetString() == ConnectionName);
    }

    private static async ValueTask<IReadOnlyCollection<PersistedSecret>> ReadSecretsAsync(
        HostApplicationFactory factory,
        string connectionId,
        CancellationToken cancellationToken
    )
    {
        using var scope = factory.CreateTenantScope(TenantId);
        await using var storeManager = await scope
            .ServiceProvider.GetRequiredService<IStoreManagerFactory>()
            .CreateAsync(cancellationToken);
        var secrets = await storeManager
            .GetStore<IConnectionStore>()
            .GetSecretsOrDefaultAsync(connectionId, cancellationToken);
        return secrets?.Value ?? [];
    }

    // Counts the rows that join a connection to a secret, whichever tenant owns them.
    private static async ValueTask<int> CountSecretRowsAsync(
        HostApplicationFactory factory,
        CancellationToken cancellationToken
    )
    {
        using var scope = factory.CreateTenantScope(TenantId);
        var dbContext = scope.ServiceProvider.GetRequiredService<OpenIdDbContext>();
        return await dbContext
            .Set<ConnectionSecretEntity>()
            .IgnoreQueryFilters()
            .CountAsync(cancellationToken);
    }

    // Reads the credentials the way a strategy does when it calls the provider.
    private static async ValueTask<T> UseCredentialsAsync<T>(
        HostApplicationFactory factory,
        string tenantId,
        string connectionId,
        Func<ConnectionCredentials, T> use,
        CancellationToken cancellationToken
    )
    {
        using var scope = factory.CreateTenantScope(tenantId);
        var serviceProvider = scope.ServiceProvider;
        await using var openIdContext = await serviceProvider
            .GetRequiredService<IOpenIdContextFactory>()
            .CreateForBackgroundAsync(serviceProvider, tenantId, cancellationToken);
        var connection = await serviceProvider
            .GetRequiredService<IConnectionResolver>()
            .GetByIdOrDefaultAsync(openIdContext, connectionId, cancellationToken);
        Assert.NotNull(connection);
        using var credentials = await serviceProvider
            .GetRequiredService<IConnectionCredentialProvider>()
            .GetActiveAsync(connection, cancellationToken);
        return use(credentials);
    }

    private static List<string> ReadValues(ConnectionCredentials credentials) =>
        credentials
            .Keys.Select(key =>
            {
                var symmetricKey = Assert.IsAssignableFrom<SymmetricSecretKey>(key);
                var writer = new ArrayBufferWriter<byte>();
                symmetricKey.ExportPrivateKey(ref writer);
                return SecureEncoding.UTF8.GetString(writer.WrittenSpan);
            })
            .ToList();

    private static async ValueTask AssertPresentedAsync(
        HostApplicationFactory factory,
        string connectionId,
        string[] expected,
        CancellationToken cancellationToken
    )
    {
        var presented = await UseCredentialsAsync(
            factory,
            TenantId,
            connectionId,
            ReadValues,
            cancellationToken
        );
        Assert.Equal(expected, presented);
    }

    #endregion
}
