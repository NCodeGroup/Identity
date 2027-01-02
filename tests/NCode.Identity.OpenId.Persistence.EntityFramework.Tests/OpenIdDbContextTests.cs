// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.EntityFramework.Stores;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using NCode.Registration;

namespace NCode.Identity.OpenId.Persistence.EntityFramework;

public sealed class OpenIdDbContextTests : IAsyncLifetime
{
    private SqliteConnection Connection { get; }
    private ServiceProvider? ScopeProvider { get; set; }
    private string? AmbientTenantId { get; set; }
    private bool AmbientIsUnscoped { get; set; }

    public OpenIdDbContextTests()
    {
        Connection = new SqliteConnection("DataSource=:memory:");
        Connection.Open();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (ScopeProvider is not null)
            await ScopeProvider.DisposeAsync();
        await Connection.DisposeAsync();
    }

    private async ValueTask<OpenIdDbContext> CreateSeededDbContextAsync(
        CancellationToken cancellationToken
    )
    {
        var accessor = new Mock<IAmbientTenantAccessor>(MockBehavior.Strict);
        accessor.Setup(x => x.TenantId).Returns(() => AmbientTenantId).Verifiable();
        accessor.Setup(x => x.IsUnscoped).Returns(() => AmbientIsUnscoped).Verifiable();

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton(accessor.Object);
        serviceCollection.AddTestOpenIdDbContext(options =>
            options.UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
        );

        ScopeProvider = serviceCollection.BuildServiceProvider();
        var dbContext = ScopeProvider.GetRequiredService<OpenIdDbContext>();
        var keyGenerator = ScopeProvider.GetRequiredService<ISurrogateKeyGenerator>();
        var tenantStore = new TenantStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            keyGenerator,
            TestPageCursorProtector.Instance,
            dbContext
        );
        var clientStore = new ClientStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            keyGenerator,
            TestPageCursorProtector.Instance,
            dbContext,
            TestCryptoServices.CreateResourceIdGenerator()
        );

        AmbientIsUnscoped = true;
        dbContext.SeedTeam(keyGenerator, "platform");
        foreach (var tenantId in new[] { "tenant-1", "tenant-2" })
        {
            await tenantStore.AddAsync(
                new PersistedTenantBuilder { TenantId = tenantId, DisplayName = tenantId }.Build(),
                cancellationToken
            );
            await dbContext.SaveChangesAsync(cancellationToken);
            await clientStore.AddAsync(
                new PersistedClientBuilder
                {
                    TenantId = tenantId,
                    ClientId = $"client-{tenantId}",
                }.Build(),
                cancellationToken
            );
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        dbContext.ChangeTracker.Clear();
        AmbientIsUnscoped = false;

        return dbContext;
    }

    private sealed class SliceRow
    {
        [Key]
        public required Guid Id { get; init; }
    }

    private sealed class SliceModelContributor : IOpenIdModelContributor
    {
        public void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<SliceRow>();
        }
    }

    // Each provider stands for a host of its own, which the process's other hosts share Entity Framework's caches with.
    private static ServiceProvider CreateHostProvider(bool registersSlice)
    {
        var serviceCollection = new ServiceCollection();
        if (registersSlice)
        {
            serviceCollection.TryAddEnumerableSingleton<
                IOpenIdModelContributor,
                SliceModelContributor
            >();
        }

        serviceCollection.AddTestOpenIdDbContext(options =>
            options.UseInMemoryDatabase("model-cache")
        );
        return serviceCollection.BuildServiceProvider();
    }

    #region Model Tests

    // See ADR-1052.
    [Fact]
    public async Task Model_WhenHostsRegisterDifferentSlices_HoldsTheEntitiesOfItsOwnHostsSlices()
    {
        await using var hostWithoutSlice = CreateHostProvider(registersSlice: false);
        await using var hostWithSlice = CreateHostProvider(registersSlice: true);
        await using var contextWithoutSlice =
            hostWithoutSlice.GetRequiredService<OpenIdDbContext>();
        await using var contextWithSlice = hostWithSlice.GetRequiredService<OpenIdDbContext>();

        var rowWithoutSlice = contextWithoutSlice.Model.FindEntityType(typeof(SliceRow));
        var rowWithSlice = contextWithSlice.Model.FindEntityType(typeof(SliceRow));

        Assert.Null(rowWithoutSlice);
        Assert.NotNull(rowWithSlice);
    }

    [Fact]
    public async Task Model_WhenHostsRegisterTheSameSlices_IsShared()
    {
        await using var firstHost = CreateHostProvider(registersSlice: true);
        await using var secondHost = CreateHostProvider(registersSlice: true);
        await using var firstContext = firstHost.GetRequiredService<OpenIdDbContext>();
        await using var secondContext = secondHost.GetRequiredService<OpenIdDbContext>();

        Assert.Same(firstContext.Model, secondContext.Model);
    }

    #endregion

    #region OnConfiguring Tests

    [Fact]
    public async Task OnConfiguring_WhenTheProviderIsRelational_SplitsQueries()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddTestOpenIdDbContext(options => options.UseSqlite(Connection));

        await using var provider = serviceCollection.BuildServiceProvider();
        await using var dbContext = provider.GetRequiredService<OpenIdDbContext>();

        var relational = RelationalOptionsExtension.Extract(
            dbContext.GetService<IDbContextOptions>()
        );

        Assert.Equal(QuerySplittingBehavior.SplitQuery, relational.QuerySplittingBehavior);
    }

    [Fact]
    public async Task OnConfiguring_WhenTheHostChoseAQuerySplittingBehavior_KeepsIt()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddTestOpenIdDbContext(options =>
            options.UseSqlite(
                Connection,
                sqlite => sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery)
            )
        );

        await using var provider = serviceCollection.BuildServiceProvider();
        await using var dbContext = provider.GetRequiredService<OpenIdDbContext>();

        var relational = RelationalOptionsExtension.Extract(
            dbContext.GetService<IDbContextOptions>()
        );

        Assert.Equal(QuerySplittingBehavior.SingleQuery, relational.QuerySplittingBehavior);
    }

    #endregion

    #region Tenant Scope Filter Tests

    [Fact]
    public async Task Query_UnsetScope_ReturnsNoTenantRows()
    {
        var dbContext = await CreateSeededDbContextAsync(CancellationToken.None);

        var clients = await dbContext.Set<ClientEntity>().ToListAsync();

        Assert.Empty(clients);
    }

    [Fact]
    public async Task Query_TenantScope_ReturnsOnlyThatTenant()
    {
        var dbContext = await CreateSeededDbContextAsync(CancellationToken.None);
        AmbientTenantId = "Tenant-2";

        var clients = await dbContext.Set<ClientEntity>().ToListAsync();

        var client = Assert.Single(clients);
        Assert.Equal("tenant-2", client.NormalizedTenantId);
    }

    [Fact]
    public async Task Query_Unscoped_ReturnsAllTenants()
    {
        var dbContext = await CreateSeededDbContextAsync(CancellationToken.None);
        AmbientIsUnscoped = true;

        var clients = await dbContext.Set<ClientEntity>().ToListAsync();

        Assert.Equal(2, clients.Count);
    }

    #endregion

    #region EnsureUnscoped Tests

    [Fact]
    public async Task EnsureUnscoped_WhenTheScopeIsATenantScope_ThrowsNamingTheOperation()
    {
        var dbContext = await CreateSeededDbContextAsync(CancellationToken.None);
        AmbientTenantId = "tenant-1";

        var exception = Assert.Throws<InvalidOperationException>(() =>
            dbContext.EnsureUnscoped("TestStore.ReadAsync")
        );

        Assert.Equal(
            "TestStore.ReadAsync reads across tenants and runs only in an unscoped scope (IAmbientTenantAccessor.BeginUnscoped).",
            exception.Message
        );
    }

    [Fact]
    public async Task EnsureUnscoped_WhenTheScopeIsUnset_Throws()
    {
        var dbContext = await CreateSeededDbContextAsync(CancellationToken.None);

        Assert.Throws<InvalidOperationException>(() =>
            dbContext.EnsureUnscoped("TestStore.ReadAsync")
        );
    }

    [Fact]
    public async Task EnsureUnscoped_WhenTheScopeIsUnscoped_DoesNotThrow()
    {
        var dbContext = await CreateSeededDbContextAsync(CancellationToken.None);
        AmbientIsUnscoped = true;

        Assert.Null(Record.Exception(() => dbContext.EnsureUnscoped("TestStore.ReadAsync")));
    }

    #endregion
}
