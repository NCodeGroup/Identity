// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Stores;

public sealed class ResourceServerStoreTests : IAsyncLifetime
{
    private const string TenantId = "tenant-1";
    private const string ResourceServerId = "rs-1";
    private const string Identifier = "https://api.example.com";

    private string DatabaseName { get; } = Guid.NewGuid().ToString("N");
    private InMemoryDatabaseRoot DatabaseRoot { get; } = new();
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private TenantStore TenantStore { get; }
    private ResourceServerStore Store { get; }

    public ResourceServerStoreTests()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddTestOpenIdDbContext(options =>
            options.UseInMemoryDatabase(DatabaseName, DatabaseRoot)
        );

        Provider = serviceCollection.BuildServiceProvider();
        DbContext = Provider.GetRequiredService<OpenIdDbContext>();
        var keyGenerator = Provider.GetRequiredService<ISurrogateKeyGenerator>();
        TenantStore = new TenantStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            keyGenerator,
            TestPageCursorProtector.Instance,
            DbContext
        );
        Store = new ResourceServerStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            keyGenerator,
            TestPageCursorProtector.Instance,
            DbContext
        );
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await DbContext.DisposeAsync();
        await Provider.DisposeAsync();
    }

    private static PersistedScope CreateScope(string value, bool isSystem = false) =>
        new()
        {
            Value = value,
            Description = $"{value} description",
            IsSystem = isSystem,
        };

    private static PersistedResourceServer CreateResourceServer(
        bool isSystem = false,
        params PersistedScope[] scopes
    ) =>
        new PersistedResourceServerBuilder
        {
            TenantId = TenantId,
            ResourceServerId = ResourceServerId,
            Identifier = Identifier,
            IsSystem = isSystem,
            Scopes = scopes,
        }.Build();

    private static PersistedRoleAssignment CreateAssignment(
        string assignmentId,
        string roleName,
        string resourceType,
        string resourceId
    ) =>
        new()
        {
            TenantId = TenantId,
            AssignmentId = assignmentId,
            PrincipalId = "subject-1",
            RoleName = roleName,
            ResourceType = resourceType,
            ResourceId = resourceId,
            ConcurrencyToken = string.Empty,
        };

    private async ValueTask SeedTenantAsync(CancellationToken cancellationToken)
    {
        DbContext.SeedTeam(Provider.GetRequiredService<ISurrogateKeyGenerator>(), "platform");
        var tenant = new PersistedTenantBuilder
        {
            TenantId = TenantId,
            DisplayName = "Tenant One",
        }.Build();

        await TenantStore.AddAsync(tenant, cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    #region AddAsync / GetOrDefaultAsync Tests

    [Fact]
    public async Task AddAsync_RoundtripsWithScopes()
    {
        await SeedTenantAsync(CancellationToken.None);

        await Store.AddAsync(
            CreateResourceServer(scopes: [CreateScope("read:x"), CreateScope("write:x")]),
            CancellationToken.None
        );
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var reloaded = await Store.GetOrDefaultAsync(ResourceServerId, CancellationToken.None);

        Assert.NotNull(reloaded);
        Assert.Equal(Identifier, reloaded.Identifier);
        Assert.Equal("Example API", reloaded.Name);
        Assert.Equal(2, reloaded.Scopes.Count);
        Assert.False(string.IsNullOrEmpty(reloaded.ConcurrencyToken));
    }

    [Fact]
    public async Task GetByIdentifierOrDefaultAsync_ReturnsMatch()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateResourceServer(), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var found = await Store.GetByIdentifierOrDefaultAsync(Identifier, CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(ResourceServerId, found.ResourceServerId);
    }

    #endregion

    #region Scope Sub-Resource Tests

    [Fact]
    public async Task AddScopeAsync_AddsScope()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateResourceServer(), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        await Store.AddScopeAsync(ResourceServerId, CreateScope("read:x"), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var reloaded = await Store.GetOrDefaultAsync(ResourceServerId, CancellationToken.None);
        Assert.NotNull(reloaded);
        Assert.Single(reloaded.Scopes);
        Assert.Equal("read:x", reloaded.Scopes.First().Value);
    }

    [Fact]
    public async Task RemoveScopeAsync_WhenSystemScope_Throws()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(
            CreateResourceServer(scopes: [CreateScope("openid", isSystem: true)]),
            CancellationToken.None
        );
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Store.RemoveScopeAsync(ResourceServerId, "openid", CancellationToken.None)
        );
    }

    [Fact]
    public async Task RemoveScopeAsync_RemovesNonSystemScope()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(
            CreateResourceServer(scopes: [CreateScope("read:x")]),
            CancellationToken.None
        );
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var removed = await Store.RemoveScopeAsync(
            ResourceServerId,
            "read:x",
            CancellationToken.None
        );
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        Assert.True(removed);
        var reloaded = await Store.GetOrDefaultAsync(ResourceServerId, CancellationToken.None);
        Assert.NotNull(reloaded);
        Assert.Empty(reloaded.Scopes);
    }

    #endregion

    #region RemoveAsync Tests

    [Fact]
    public async Task RemoveAsync_WhenSystem_Throws()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateResourceServer(isSystem: true), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Store.RemoveAsync(ResourceServerId, CancellationToken.None)
        );
    }

    [Fact]
    public async Task RemoveAsync_RemovesNonSystem()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(
            CreateResourceServer(scopes: [CreateScope("read:x")]),
            CancellationToken.None
        );
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        await Store.RemoveAsync(ResourceServerId, CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var reloaded = await Store.GetOrDefaultAsync(ResourceServerId, CancellationToken.None);
        Assert.Null(reloaded);
    }

    [Fact]
    public async Task RemoveAsync_RemovesTheRoleAssignmentsAtTheResourceServersNode()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateResourceServer(), CancellationToken.None);
        var roleAssignmentStore = new RoleAssignmentStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            Provider.GetRequiredService<ISurrogateKeyGenerator>(),
            TestPageCursorProtector.Instance,
            DbContext
        );
        await roleAssignmentStore.AddAsync(
            CreateAssignment("assign-1", "Owner", "resource_server", "rs-1"),
            CancellationToken.None
        );
        await roleAssignmentStore.AddAsync(
            CreateAssignment("assign-2", "Owner", "resource_server", "rs-2"),
            CancellationToken.None
        );
        await roleAssignmentStore.AddAsync(
            CreateAssignment("assign-3", "TenantAdmin", "tenant", TenantId),
            CancellationToken.None
        );
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        await Store.RemoveAsync(ResourceServerId, CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var remaining = await DbContext
            .RoleAssignments.IgnoreQueryFilters()
            .Select(entity => entity.AssignmentId)
            .OrderBy(assignmentId => assignmentId)
            .ToListAsync();
        Assert.Equal(["assign-2", "assign-3"], remaining);
    }

    #endregion

    #region Settings Sub-Resource Tests

    [Fact]
    public async Task UpdateSettingsAsync_UpdatesValueAndBumpsToken()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateResourceServer(), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var loaded = await Store.GetOrDefaultAsync(ResourceServerId, CancellationToken.None);
        Assert.NotNull(loaded);
        var settings = loaded.Settings;
        var originalToken = settings.ConcurrencyToken;
        settings.Value = JsonSerializer.SerializeToElement(
            new Dictionary<string, object> { ["token_lifetime"] = 3600 }
        );

        await Store.UpdateSettingsAsync(settings, CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        Assert.NotEqual(originalToken, settings.ConcurrencyToken);
        var reloaded = await Store.GetOrDefaultAsync(ResourceServerId, CancellationToken.None);
        Assert.NotNull(reloaded);
        Assert.True(reloaded.Settings.Value.TryGetProperty("token_lifetime", out var lifetime));
        Assert.Equal(3600, lifetime.GetInt32());
    }

    [Fact]
    public async Task UpdateSettingsAsync_WhenConcurrencyMismatch_Throws()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateResourceServer(), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var loaded = await Store.GetOrDefaultAsync(ResourceServerId, CancellationToken.None);
        Assert.NotNull(loaded);
        var settings = loaded.Settings;
        settings.ConcurrencyToken = "stale";

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await Store.UpdateSettingsAsync(settings, CancellationToken.None)
        );
    }

    #endregion

    #region Secret Sub-Resource Tests

    private static PersistedSecret CreateSecret(string secretId) =>
        new PersistedSecretBuilder
        {
            SecretId = secretId,
            Use = "sig",
            Algorithm = "RS256",
            CreatedWhen = DateTimeOffset.UtcNow,
            ExpiresWhen = DateTimeOffset.UtcNow.AddYears(1),
            ActivatesWhen = DateTimeOffset.UtcNow,
            RetiresWhen = DateTimeOffset.UtcNow.AddYears(1),
            SecretType = "rsa",
            SecretEncoding = NCode.Secrets.SecretEncodings.Pkcs8,
            KeySizeBits = 2048,
            EncodedValue = "encoded",
        }.Build();

    [Fact]
    public async Task AddSecretAsync_ThenGetSecrets_RoundtripsAndBumpsToken()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateResourceServer(), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var before = await Store.GetSecretsProjectionOrDefaultAsync(
            ResourceServerId,
            CancellationToken.None
        );
        Assert.NotNull(before);
        var originalToken = before.ConcurrencyToken;

        await Store.AddSecretAsync(ResourceServerId, CreateSecret("s-1"), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var secrets = await Store.GetSecretsProjectionOrDefaultAsync(
            ResourceServerId,
            CancellationToken.None
        );
        Assert.NotNull(secrets);
        Assert.Equal("s-1", Assert.Single(secrets.Secrets).SecretId);
        Assert.NotEqual(originalToken, secrets.ConcurrencyToken);
    }

    [Fact]
    public async Task GetSecretOrDefaultAsync_ReturnsScopedSecret()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateResourceServer(), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        await Store.AddSecretAsync(ResourceServerId, CreateSecret("s-1"), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var secret = await Store.GetSecretOrDefaultAsync(
            ResourceServerId,
            "s-1",
            CancellationToken.None
        );

        Assert.NotNull(secret);
        Assert.Equal(TenantId, secret.TenantId);
        Assert.Equal(ResourceServerId, secret.ResourceServerId);
        Assert.Equal("s-1", secret.Value.SecretId);
    }

    [Fact]
    public async Task UpdateSecretAsync_UpdatesMetadataOnly()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateResourceServer(), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        await Store.AddSecretAsync(ResourceServerId, CreateSecret("s-1"), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var secret = await Store.GetSecretOrDefaultAsync(
            ResourceServerId,
            "s-1",
            CancellationToken.None
        );
        Assert.NotNull(secret);
        var existing = secret.Value;
        var updated = new PersistedSecretBuilder
        {
            SecretId = existing.SecretId,
            ConcurrencyToken = existing.ConcurrencyToken,
            Use = "enc",
            Algorithm = existing.Algorithm,
            CreatedWhen = existing.CreatedWhen,
            ExpiresWhen = DateTimeOffset.UtcNow.AddYears(2),
            ActivatesWhen = existing.CreatedWhen,
            RetiresWhen = DateTimeOffset.UtcNow.AddYears(2),
            SecretType = existing.SecretType,
            SecretEncoding = existing.SecretEncoding,
            Origin = existing.Origin,
            KeySizeBits = existing.KeySizeBits,
            EncodedValue = existing.EncodedValue,
        }.Build();

        await Store.UpdateSecretAsync(ResourceServerId, updated, CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var reloaded = await Store.GetSecretOrDefaultAsync(
            ResourceServerId,
            "s-1",
            CancellationToken.None
        );
        Assert.NotNull(reloaded);
        Assert.Equal("enc", reloaded.Value.Use);
    }

    [Fact]
    public async Task RemoveSecretAsync_RemovesSecret()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateResourceServer(), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        await Store.AddSecretAsync(ResourceServerId, CreateSecret("s-1"), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var removed = await Store.RemoveSecretAsync(
            ResourceServerId,
            "s-1",
            CancellationToken.None
        );
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        Assert.True(removed);
        var secrets = await Store.GetSecretsProjectionOrDefaultAsync(
            ResourceServerId,
            CancellationToken.None
        );
        Assert.NotNull(secrets);
        Assert.Empty(secrets.Secrets);
    }

    [Fact]
    public async Task RemoveAsync_AlsoRemovesSecrets()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateResourceServer(), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        await Store.AddSecretAsync(ResourceServerId, CreateSecret("s-1"), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        await Store.RemoveAsync(ResourceServerId, CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        Assert.Null(await Store.GetOrDefaultAsync(ResourceServerId, CancellationToken.None));
        Assert.Null(
            await Store.GetSecretsProjectionOrDefaultAsync(ResourceServerId, CancellationToken.None)
        );
    }

    #endregion

    #region Runtime Query Tests

    private async ValueTask AddServerAsync(
        string resourceServerId,
        string identifier,
        bool isSystem,
        bool isDisabled,
        string[] scopes,
        CancellationToken cancellationToken
    )
    {
        var resourceServer = new PersistedResourceServerBuilder
        {
            TenantId = TenantId,
            ResourceServerId = resourceServerId,
            Identifier = identifier,
            Name = resourceServerId,
            IsSystem = isSystem,
            IsDisabled = isDisabled,
            Scopes = scopes.Select(scope => CreateScope(scope)).ToList(),
        }.Build();

        await Store.AddAsync(resourceServer, cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    [Fact]
    public async Task GetEnabledScopesAsync_WhenNoFilter_ReturnsAllEnabledScopes()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddServerAsync(
            "rs-a",
            "urn:a",
            isSystem: false,
            isDisabled: false,
            ["read:a", "write:a"],
            CancellationToken.None
        );
        await AddServerAsync(
            "rs-dead",
            "urn:dead",
            isSystem: false,
            isDisabled: true,
            ["read:dead"],
            CancellationToken.None
        );

        var scopes = await Store.GetEnabledScopesAsync(scopeValues: null, CancellationToken.None);

        var values = scopes.Select(scope => scope.Value).ToHashSet();
        Assert.Contains("read:a", values);
        Assert.Contains("write:a", values);
        Assert.DoesNotContain("read:dead", values);
    }

    [Fact]
    public async Task GetEnabledScopesAsync_WhenFiltered_ReturnsOnlyMatchingValues()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddServerAsync(
            "rs-a",
            "urn:a",
            isSystem: false,
            isDisabled: false,
            ["read:a", "write:a"],
            CancellationToken.None
        );

        var scopes = await Store.GetEnabledScopesAsync(["read:a"], CancellationToken.None);

        Assert.Single(scopes);
        Assert.Equal("read:a", scopes.First().Value);
    }

    [Fact]
    public async Task GetEnabledIdentifiersAsync_ExcludesDisabled()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddServerAsync(
            "rs-a",
            "urn:a",
            isSystem: false,
            isDisabled: false,
            ["read:a"],
            CancellationToken.None
        );
        await AddServerAsync(
            "rs-dead",
            "urn:dead",
            isSystem: false,
            isDisabled: true,
            ["read:dead"],
            CancellationToken.None
        );

        var identifiers = await Store.GetEnabledIdentifiersAsync(CancellationToken.None);

        Assert.Equal(["urn:a"], identifiers);
    }

    [Fact]
    public async Task GetEnabledScopeProjectionsByScopesAsync_ReturnsOwningEnabledServers()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddServerAsync(
            "rs-a",
            "urn:a",
            isSystem: false,
            isDisabled: false,
            ["read:x", "write:a"],
            CancellationToken.None
        );
        await AddServerAsync(
            "rs-b",
            "urn:b",
            isSystem: false,
            isDisabled: false,
            ["read:b"],
            CancellationToken.None
        );
        await AddServerAsync(
            "rs-dead",
            "urn:dead",
            isSystem: false,
            isDisabled: true,
            ["read:x"],
            CancellationToken.None
        );

        var projections = await Store.GetEnabledScopeProjectionsByScopesAsync(
            ["read:x"],
            CancellationToken.None
        );

        var projection = Assert.Single(projections);
        Assert.Equal("rs-a", projection.ResourceServerId);
        Assert.Contains("read:x", projection.ScopeValues);
    }

    [Fact]
    public async Task GetEnabledScopeProjectionsBySystemOrIdsAsync_ReturnsSystemAndGranted()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddServerAsync(
            "rs-sys",
            "urn:sys",
            isSystem: true,
            isDisabled: false,
            ["openid"],
            CancellationToken.None
        );
        await AddServerAsync(
            "rs-granted",
            "urn:granted",
            isSystem: false,
            isDisabled: false,
            ["read:g"],
            CancellationToken.None
        );
        await AddServerAsync(
            "rs-other",
            "urn:other",
            isSystem: false,
            isDisabled: false,
            ["read:o"],
            CancellationToken.None
        );
        await AddServerAsync(
            "rs-dead",
            "urn:dead",
            isSystem: true,
            isDisabled: true,
            ["dead"],
            CancellationToken.None
        );

        var projections = await Store.GetEnabledScopeProjectionsBySystemOrIdsAsync(
            ["rs-granted"],
            CancellationToken.None
        );

        var ids = projections.Select(projection => projection.ResourceServerId).ToHashSet();
        Assert.Contains("rs-sys", ids);
        Assert.Contains("rs-granted", ids);
        Assert.DoesNotContain("rs-other", ids);
        Assert.DoesNotContain("rs-dead", ids);
    }

    [Fact]
    public async Task FindEnabledByScopesAsync_ReturnsOwningEnabledServersWithSecrets()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddServerAsync(
            "rs-a",
            "urn:a",
            isSystem: false,
            isDisabled: false,
            ["read:x"],
            CancellationToken.None
        );
        await AddServerAsync(
            "rs-b",
            "urn:b",
            isSystem: false,
            isDisabled: false,
            ["read:y"],
            CancellationToken.None
        );
        await AddServerAsync(
            "rs-dead",
            "urn:dead",
            isSystem: false,
            isDisabled: true,
            ["read:x"],
            CancellationToken.None
        );

        var matches = await Store.FindEnabledByScopesAsync(
            ["read:x"],
            identifiers: null,
            CancellationToken.None
        );

        var match = Assert.Single(matches);
        Assert.Equal("rs-a", match.ResourceServerId);
        Assert.NotNull(match.Secrets);
    }

    [Fact]
    public async Task FindEnabledByScopesAsync_WhenIdentifiersProvided_NarrowsByIdentifier()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddServerAsync(
            "rs-a",
            "urn:a",
            isSystem: false,
            isDisabled: false,
            ["read:x"],
            CancellationToken.None
        );
        await AddServerAsync(
            "rs-b",
            "urn:b",
            isSystem: false,
            isDisabled: false,
            ["read:x"],
            CancellationToken.None
        );
        await AddServerAsync(
            "rs-c",
            "urn:c",
            isSystem: false,
            isDisabled: false,
            ["read:x"],
            CancellationToken.None
        );

        var matches = await Store.FindEnabledByScopesAsync(
            ["read:x"],
            ["urn:a", "urn:b"],
            CancellationToken.None
        );

        var identifiers = matches.Select(match => match.Identifier).ToList();
        Assert.Equal(["urn:a", "urn:b"], identifiers);
    }

    #endregion

    #region GetIdPageByManagedSecretAsync Tests

    private static PersistedSecret CreateManagedSecret(string secretId, string? managedBy) =>
        new PersistedSecretBuilder
        {
            SecretId = secretId,
            Use = "sig",
            Algorithm = "RS256",
            CreatedWhen = DateTimeOffset.UtcNow,
            ExpiresWhen = DateTimeOffset.UtcNow.AddYears(1),
            ActivatesWhen = DateTimeOffset.UtcNow,
            RetiresWhen = DateTimeOffset.UtcNow.AddYears(1),
            SecretType = "rsa",
            SecretEncoding = NCode.Secrets.SecretEncodings.Pkcs8,
            KeySizeBits = 2048,
            EncodedValue = "encoded",
            ManagedBy = managedBy,
        }.Build();

    private async ValueTask AddServerWithSecretAsync(
        string tenantId,
        string resourceServerId,
        string? managedBy,
        CancellationToken cancellationToken
    )
    {
        var resourceServer = new PersistedResourceServerBuilder
        {
            TenantId = tenantId,
            ResourceServerId = resourceServerId,
            Identifier = $"urn:{resourceServerId}",
            Name = resourceServerId,
            Secrets = [CreateManagedSecret($"secret-{resourceServerId}", managedBy)],
        }.Build();

        await Store.AddAsync(resourceServer, cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    [Fact]
    public async Task GetIdPageByManagedSecretAsync_WhenSomeServersHoldNoManagedSecret_ReturnsOnlyTheOthers()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddServerWithSecretAsync(
            TenantId,
            "rs-managed",
            SecretManagers.KeyRollover,
            CancellationToken.None
        );
        await AddServerWithSecretAsync(TenantId, "rs-plain", null, CancellationToken.None);
        await AddServerWithSecretAsync(TenantId, "rs-other", "other", CancellationToken.None);

        var page = await Store.GetIdPageByManagedSecretAsync(
            SecretManagers.KeyRollover,
            new PageRequest { Limit = 10 },
            CancellationToken.None
        );

        Assert.Equal(["rs-managed"], page.Items);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task GetIdPageByManagedSecretAsync_WhenTheLimitIsOne_PagesAcrossTwoPages()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddServerWithSecretAsync(
            TenantId,
            "rs-a",
            SecretManagers.KeyRollover,
            CancellationToken.None
        );
        await AddServerWithSecretAsync(
            TenantId,
            "rs-b",
            SecretManagers.KeyRollover,
            CancellationToken.None
        );

        var first = await Store.GetIdPageByManagedSecretAsync(
            SecretManagers.KeyRollover,
            new PageRequest { Limit = 1 },
            CancellationToken.None
        );

        Assert.Single(first.Items);
        Assert.NotNull(first.NextCursor);

        var second = await Store.GetIdPageByManagedSecretAsync(
            SecretManagers.KeyRollover,
            new PageRequest { Limit = 1, Cursor = first.NextCursor },
            CancellationToken.None
        );

        Assert.Single(second.Items);
        Assert.Null(second.NextCursor);
        Assert.Equal(["rs-a", "rs-b"], first.Items.Concat(second.Items).Order().ToArray());
    }

    [Fact]
    public async Task GetIdPageByManagedSecretAsync_WhenScopedToATenant_ReturnsNoOtherTenantsServers()
    {
        await SeedTenantAsync(CancellationToken.None);
        await TenantStore.AddAsync(
            new PersistedTenantBuilder
            {
                TenantId = "tenant-2",
                DisplayName = "Tenant Two",
            }.Build(),
            CancellationToken.None
        );
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();
        await AddServerWithSecretAsync(
            TenantId,
            "rs-one",
            SecretManagers.KeyRollover,
            CancellationToken.None
        );
        await AddServerWithSecretAsync(
            "tenant-2",
            "rs-two",
            SecretManagers.KeyRollover,
            CancellationToken.None
        );

        var accessor = new ScopedAmbientTenantAccessor { TenantId = TenantId };
        var options = new DbContextOptionsBuilder<OpenIdDbContext>()
            .UseInMemoryDatabase(DatabaseName, DatabaseRoot)
            .UseApplicationServiceProvider(Provider)
            .Options;
        await using var scopedDbContext = new OpenIdDbContext(
            options,
            accessor,
            [new CoreModelContributor()],
            []
        );
        var scopedStore = new ResourceServerStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            Provider.GetRequiredService<ISurrogateKeyGenerator>(),
            TestPageCursorProtector.Instance,
            scopedDbContext
        );

        var page = await scopedStore.GetIdPageByManagedSecretAsync(
            SecretManagers.KeyRollover,
            new PageRequest { Limit = 10 },
            CancellationToken.None
        );

        Assert.Equal(["rs-one"], page.Items);
    }

    private sealed class ScopedAmbientTenantAccessor : IAmbientTenantAccessor
    {
        public string? TenantId { get; init; }

        public bool IsScoped => TenantId is not null;

        public bool IsUnscoped => false;

        public string? UnscopedReason => null;

        public IDisposable BeginScope(string tenantId) => throw new NotSupportedException();

        public IDisposable BeginUnscoped(string reason) => throw new NotSupportedException();
    }

    #endregion
}
