// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Stores;

public sealed class ConnectionStoreTests : IAsyncLifetime
{
    private const string TenantId = "tenant-1";
    private const string ConnectionId = "conn-1";

    private string? AmbientTenantId { get; set; }
    private bool AmbientIsUnscoped { get; set; } = true;
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private TenantStore TenantStore { get; }
    private ConnectionStore Store { get; }

    public ConnectionStoreTests()
    {
        var accessor = new Mock<IAmbientTenantAccessor>();
        accessor.Setup(x => x.TenantId).Returns(() => AmbientTenantId);
        accessor.Setup(x => x.IsScoped).Returns(() => AmbientTenantId is not null);
        accessor.Setup(x => x.IsUnscoped).Returns(() => AmbientIsUnscoped);

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton(accessor.Object);
        serviceCollection.AddTestOpenIdDbContext(options =>
            options.UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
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
        Store = new ConnectionStore(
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

    private static PersistedConnection CreateConnection(
        string connectionId = ConnectionId,
        string name = "Local",
        bool isSystem = false,
        string strategy = "local",
        bool isEnabled = true
    ) =>
        new PersistedConnectionBuilder
        {
            TenantId = TenantId,
            ConnectionId = connectionId,
            Name = name,
            Strategy = strategy,
            IsSystem = isSystem,
            IsEnabled = isEnabled,
        }.Build();

    private static PersistedRoleAssignment CreateAssignment(
        string assignmentId,
        string resourceId
    ) =>
        new()
        {
            TenantId = TenantId,
            AssignmentId = assignmentId,
            PrincipalId = "subject-1",
            RoleName = "Owner",
            ResourceType = OpenIdResourceTypes.Connection,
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

    private async ValueTask AddAndSaveAsync(
        PersistedConnection connection,
        CancellationToken cancellationToken
    )
    {
        await Store.AddAsync(connection, cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    [Fact]
    public async Task AddAsync_RoundtripsById()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection(), CancellationToken.None);

        var reloaded = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);

        Assert.NotNull(reloaded);
        Assert.Equal(TenantId, reloaded.TenantId);
        Assert.Equal("Local", reloaded.Name);
        Assert.Equal("local", reloaded.Strategy);
        Assert.Equal("Username and password", reloaded.DisplayName);
        Assert.True(reloaded.IsEnabled);
        Assert.Equal("default", reloaded.Options.GetProperty("store").GetString());
        Assert.False(string.IsNullOrEmpty(reloaded.ConcurrencyToken));
        Assert.False(string.IsNullOrEmpty(reloaded.Settings.ConcurrencyToken));
    }

    [Fact]
    public async Task AddAsync_RoundtripsTheSystemFlag()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection(isSystem: true), CancellationToken.None);

        var reloaded = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);

        Assert.NotNull(reloaded);
        Assert.True(reloaded.IsSystem);
    }

    [Fact]
    public async Task GetByNameOrDefaultAsync_IsCaseInsensitive()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection(), CancellationToken.None);

        var found = await Store.GetByNameOrDefaultAsync("LOCAL", CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(ConnectionId, found.ConnectionId);
    }

    [Fact]
    public async Task GetByNameOrDefaultAsync_SeesAConnectionAddedBeforeSave()
    {
        await SeedTenantAsync(CancellationToken.None);

        await Store.AddAsync(CreateConnection(), CancellationToken.None);
        var found = await Store.GetByNameOrDefaultAsync("local", CancellationToken.None);
        var foundById = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);

        Assert.NotNull(found);
        Assert.NotNull(foundById);
    }

    [Fact]
    public async Task GetByNameOrDefaultAsync_WhenMissing_ReturnsNull()
    {
        await SeedTenantAsync(CancellationToken.None);

        var found = await Store.GetByNameOrDefaultAsync("missing", CancellationToken.None);

        Assert.Null(found);
    }

    [Fact]
    public async Task GetAllAsync_OrdersByName()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateConnection("conn-b", "beta"), CancellationToken.None);
        await Store.AddAsync(CreateConnection("conn-c", "gamma"), CancellationToken.None);
        await Store.AddAsync(CreateConnection("conn-a", "alpha"), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var all = await Store.GetAllAsync(CancellationToken.None);

        Assert.Equal(["alpha", "beta", "gamma"], all.Select(connection => connection.Name));
    }

    [Fact]
    public async Task GetAllAsync_IncludesAConnectionAddedBeforeSave()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection("conn-a", "alpha"), CancellationToken.None);
        await Store.AddAsync(CreateConnection("conn-b", "beta"), CancellationToken.None);

        var all = await Store.GetAllAsync(CancellationToken.None);

        Assert.Equal(["alpha", "beta"], all.Select(connection => connection.Name));
    }

    [Fact]
    public async Task GetAllAsync_OmitsATrackedConnectionOfAnotherTenant()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateConnection("conn-a", "alpha"), CancellationToken.None);
        AmbientIsUnscoped = false;
        AmbientTenantId = "tenant-2";

        var all = await Store.GetAllAsync(CancellationToken.None);

        Assert.Empty(all);
    }

    [Fact]
    public async Task GetEnabledSignInProjectionsAsync_WhenNoNames_ReturnsTheEnabledOnesOrderedByName()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateConnection("conn-b", "beta"), CancellationToken.None);
        await Store.AddAsync(
            CreateConnection("conn-c", "gamma", isEnabled: false),
            CancellationToken.None
        );
        await Store.AddAsync(CreateConnection("conn-a", "alpha"), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var enabled = await Store.GetEnabledSignInProjectionsAsync(null, CancellationToken.None);

        Assert.Equal(["alpha", "beta"], enabled.Select(connection => connection.Name));
    }

    [Fact]
    public async Task GetEnabledSignInProjectionsAsync_WhenNamesDifferInCase_MatchesThemCaseInsensitively()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateConnection("conn-a", "Alpha"), CancellationToken.None);
        await Store.AddAsync(CreateConnection("conn-b", "beta"), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var enabled = await Store.GetEnabledSignInProjectionsAsync(
            ["ALPHA"],
            CancellationToken.None
        );

        Assert.Equal(["Alpha"], enabled.Select(connection => connection.Name));
    }

    [Fact]
    public async Task GetEnabledSignInProjectionsAsync_WhenNamesAreEmpty_ReturnsNothing()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection("conn-a", "alpha"), CancellationToken.None);
        DbContext.ChangeTracker.Clear();

        var enabled = await Store.GetEnabledSignInProjectionsAsync([], CancellationToken.None);

        Assert.Empty(enabled);
    }

    [Fact]
    public async Task GetEnabledSignInProjectionsAsync_WhenAListedConnectionIsDisabled_OmitsIt()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(
            CreateConnection("conn-a", "alpha", isEnabled: false),
            CancellationToken.None
        );
        DbContext.ChangeTracker.Clear();

        var enabled = await Store.GetEnabledSignInProjectionsAsync(
            ["alpha"],
            CancellationToken.None
        );

        Assert.Empty(enabled);
    }

    [Fact]
    public async Task GetEnabledSignInProjectionsAsync_WhenAnotherTenantIsAmbient_OmitsTheTenantsConnections()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection("conn-a", "alpha"), CancellationToken.None);
        DbContext.ChangeTracker.Clear();
        AmbientIsUnscoped = false;
        AmbientTenantId = "tenant-2";

        var enabled = await Store.GetEnabledSignInProjectionsAsync(null, CancellationToken.None);

        Assert.Empty(enabled);
    }

    [Fact]
    public async Task GetSignInProjectionOrDefaultAsync_ReturnsWhatASignInReads()
    {
        await SeedTenantAsync(CancellationToken.None);
        var connection = new PersistedConnectionBuilder
        {
            TenantId = TenantId,
            ConnectionId = ConnectionId,
            Name = "Corp",
            Strategy = "oidc",
            DisplayName = "Corp sign-in",
            IsEnabled = false,
            Options = JsonElement.Parse("""{"issuer":"https://idp.example.test"}"""),
            Settings = JsonElement.Parse("""{"password_min_length":12}"""),
        }.Build();
        await AddAndSaveAsync(connection, CancellationToken.None);

        var projection = await Store.GetSignInProjectionOrDefaultAsync(
            "CONN-1",
            CancellationToken.None
        );

        Assert.NotNull(projection);
        Assert.Equal(TenantId, projection.TenantId);
        Assert.Equal(ConnectionId, projection.ConnectionId);
        Assert.Equal("Corp", projection.Name);
        Assert.Equal("oidc", projection.Strategy);
        Assert.Equal("Corp sign-in", projection.DisplayName);
        Assert.False(projection.IsEnabled);
        Assert.True(JsonElement.DeepEquals(connection.Options, projection.Options));
        Assert.True(JsonElement.DeepEquals(connection.Settings.Value, projection.Settings));
    }

    [Fact]
    public async Task GetSignInProjectionOrDefaultAsync_WhenMissing_ReturnsNull()
    {
        await SeedTenantAsync(CancellationToken.None);

        var projection = await Store.GetSignInProjectionOrDefaultAsync(
            "missing",
            CancellationToken.None
        );

        Assert.Null(projection);
    }

    [Fact]
    public async Task GetSignInProjectionOrDefaultAsync_WhenAnotherTenantIsAmbient_ReturnsNull()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection(), CancellationToken.None);
        AmbientIsUnscoped = false;
        AmbientTenantId = "tenant-2";

        var projection = await Store.GetSignInProjectionOrDefaultAsync(
            ConnectionId,
            CancellationToken.None
        );

        Assert.Null(projection);
    }

    [Fact]
    public async Task GetSignInProjectionByNameOrDefaultAsync_IsCaseInsensitive()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection(), CancellationToken.None);

        var projection = await Store.GetSignInProjectionByNameOrDefaultAsync(
            "LOCAL",
            CancellationToken.None
        );

        Assert.NotNull(projection);
        Assert.Equal(ConnectionId, projection.ConnectionId);
    }

    [Fact]
    public async Task GetSignInProjectionByNameOrDefaultAsync_WhenMissing_ReturnsNull()
    {
        await SeedTenantAsync(CancellationToken.None);

        var projection = await Store.GetSignInProjectionByNameOrDefaultAsync(
            "missing",
            CancellationToken.None
        );

        Assert.Null(projection);
    }

    [Fact]
    public async Task GetSummaryProjectionsByStrategyAsync_ReturnsEnabledAndDisabledConnectionsOfThatStrategyOnly()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(
            CreateConnection("conn-b", "beta", isEnabled: false),
            CancellationToken.None
        );
        await Store.AddAsync(CreateConnection("conn-a", "alpha"), CancellationToken.None);
        await Store.AddAsync(
            CreateConnection("conn-c", "corp", strategy: "federated"),
            CancellationToken.None
        );
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var local = await Store.GetSummaryProjectionsByStrategyAsync(
            "local",
            CancellationToken.None
        );

        Assert.Equal(["alpha", "beta"], local.Select(connection => connection.Name));
    }

    [Fact]
    public async Task GetSummaryProjectionsByStrategyAsync_WhenAnotherTenantIsAmbient_OmitsTheTenantsConnections()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection("conn-a", "alpha"), CancellationToken.None);
        DbContext.ChangeTracker.Clear();
        AmbientIsUnscoped = false;
        AmbientTenantId = "tenant-2";

        var local = await Store.GetSummaryProjectionsByStrategyAsync(
            "local",
            CancellationToken.None
        );

        Assert.Empty(local);
    }

    [Fact]
    public async Task GetSummaryProjectionPageAsync_PagesThroughConnections()
    {
        await SeedTenantAsync(CancellationToken.None);
        await Store.AddAsync(CreateConnection("conn-a", "alpha"), CancellationToken.None);
        await Store.AddAsync(CreateConnection("conn-b", "beta"), CancellationToken.None);
        await Store.AddAsync(CreateConnection("conn-c", "gamma"), CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var first = await Store.GetSummaryProjectionPageAsync(
            new PageRequest { Limit = 2 },
            CancellationToken.None
        );
        var second = await Store.GetSummaryProjectionPageAsync(
            new PageRequest { Limit = 2, Cursor = first.NextCursor },
            CancellationToken.None
        );

        Assert.Equal(2, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        Assert.Single(second.Items);
        Assert.Null(second.NextCursor);
        // The pages follow the surrogate keys, which two connections added in one millisecond get in any order.
        var names = first.Items.Concat(second.Items).Select(projection => projection.Name);
        Assert.Equal(["alpha", "beta", "gamma"], names.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task GetSummaryProjectionPageAsync_WhenTheLastPageIsFull_ReturnsNoCursor()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection("conn-a", "alpha"), CancellationToken.None);

        var page = await Store.GetSummaryProjectionPageAsync(
            new PageRequest { Limit = 1 },
            CancellationToken.None
        );

        Assert.Single(page.Items);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task GetSummaryProjectionPageAsync_ReturnsTheColumnsOfAConnection()
    {
        await SeedTenantAsync(CancellationToken.None);
        var connection = CreateConnection(isSystem: true, isEnabled: false);
        await AddAndSaveAsync(connection, CancellationToken.None);

        var page = await Store.GetSummaryProjectionPageAsync(
            new PageRequest { Limit = 1 },
            CancellationToken.None
        );

        var projection = Assert.Single(page.Items);
        Assert.Equal(TenantId, projection.TenantId);
        Assert.Equal(ConnectionId, projection.ConnectionId);
        Assert.Equal(connection.ConcurrencyToken, projection.ConcurrencyToken);
        Assert.Equal("Local", projection.Name);
        Assert.Equal("local", projection.Strategy);
        Assert.Equal("Username and password", projection.DisplayName);
        Assert.True(projection.IsSystem);
        Assert.False(projection.IsEnabled);
        Assert.Equal("default", projection.Options.GetProperty("store").GetString());
    }

    [Fact]
    public async Task UpdateAsync_UpdatesMutableMembers()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection(), CancellationToken.None);

        var loaded = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);
        Assert.NotNull(loaded);
        loaded.DisplayName = "Renamed";
        loaded.IsEnabled = false;
        await Store.UpdateAsync(loaded, CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var reloaded = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);
        Assert.NotNull(reloaded);
        Assert.Equal("Renamed", reloaded.DisplayName);
        Assert.False(reloaded.IsEnabled);
    }

    [Fact]
    public async Task UpdateAsync_WhenConcurrencyMismatch_Throws()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection(), CancellationToken.None);

        var loaded = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);
        Assert.NotNull(loaded);
        loaded.ConcurrencyToken = "stale";

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await Store.UpdateAsync(loaded, CancellationToken.None)
        );
    }

    [Fact]
    public async Task UpdateSettingsAsync_UpdatesValueAndBumpsToken()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection(), CancellationToken.None);

        var loaded = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);
        Assert.NotNull(loaded);
        var settings = loaded.Settings;
        var originalToken = settings.ConcurrencyToken;
        settings.Value = JsonSerializer.SerializeToElement(
            new Dictionary<string, object> { ["password_min_length"] = 12 }
        );

        await Store.UpdateSettingsAsync(settings, CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        Assert.NotEqual(originalToken, settings.ConcurrencyToken);
        var reloaded = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);
        Assert.NotNull(reloaded);
        Assert.Equal(12, reloaded.Settings.Value.GetProperty("password_min_length").GetInt32());
    }

    [Fact]
    public async Task UpdateSettingsAsync_WhenConcurrencyMismatch_Throws()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection(), CancellationToken.None);

        var loaded = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);
        Assert.NotNull(loaded);
        var settings = loaded.Settings;
        settings.ConcurrencyToken = "stale";

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await Store.UpdateSettingsAsync(settings, CancellationToken.None)
        );
    }

    [Fact]
    public async Task RemoveAsync_RemovesTheConnection()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection(), CancellationToken.None);

        await Store.RemoveAsync(ConnectionId, CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var reloaded = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);
        Assert.Null(reloaded);
    }

    [Fact]
    public async Task RemoveAsync_RemovesTheRoleAssignmentsAtTheConnectionsNode()
    {
        await SeedTenantAsync(CancellationToken.None);
        await AddAndSaveAsync(CreateConnection(), CancellationToken.None);
        await AddAndSaveAsync(CreateConnection("conn-2", "other"), CancellationToken.None);
        var roleAssignmentStore = new RoleAssignmentStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            Provider.GetRequiredService<ISurrogateKeyGenerator>(),
            TestPageCursorProtector.Instance,
            DbContext
        );
        await roleAssignmentStore.AddAsync(
            CreateAssignment("assign-1", ConnectionId),
            CancellationToken.None
        );
        await roleAssignmentStore.AddAsync(
            CreateAssignment("assign-2", "conn-2"),
            CancellationToken.None
        );
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        await Store.RemoveAsync(ConnectionId, CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        var remaining = await DbContext
            .RoleAssignments.IgnoreQueryFilters()
            .Select(entity => entity.AssignmentId)
            .ToListAsync();
        Assert.Equal(["assign-2"], remaining);
    }

    [Fact]
    public void Model_RejectsADuplicateNamePerTenantThroughAUniqueIndex()
    {
        var entityType = DbContext.Model.FindEntityType(typeof(ConnectionEntity));

        Assert.NotNull(entityType);
        var index = Assert.Single(
            entityType.GetIndexes(),
            candidate =>
                candidate.IsUnique
                && candidate
                    .Properties.Select(property => property.Name)
                    .SequenceEqual([
                        nameof(ConnectionEntity.NormalizedTenantId),
                        nameof(ConnectionEntity.NormalizedName),
                    ])
        );
        Assert.True(index.IsUnique);
    }
}
