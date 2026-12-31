// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Persistence.EntityFramework.Entities;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using NCode.Registration;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Stores;

// A package's entity that a tenant or no tenant owns, such as a dispatched job, is erased with its tenant and keeps the
// rows of other tenants and of the platform (ADR-1212, ADR-1558). The contributed entity changes the model, which
// Entity Framework caches per context type, so this context disables that caching.
public sealed class TenantStoreOptionalTenantEntityRemovalTests : IAsyncLifetime
{
    private const string TenantOneId = "tenant-1";
    private const string TenantTwoId = "tenant-2";

    private SqliteConnection Connection { get; }
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private TenantStore Store { get; }

    public TenantStoreOptionalTenantEntityRemovalTests()
    {
        Connection = new SqliteConnection("DataSource=:memory:");
        Connection.Open();

        var serviceCollection = new ServiceCollection();
        serviceCollection.TryAddEnumerableSingleton<
            IOpenIdModelContributor,
            TestOwnedJobModelContributor
        >();
        serviceCollection.AddTestOpenIdDbContext(options =>
            options.UseSqlite(Connection).EnableServiceProviderCaching(false)
        );
        Provider = serviceCollection.BuildServiceProvider();

        DbContext = Provider.GetRequiredService<OpenIdDbContext>();
        DbContext.Database.EnsureCreated();

        var keyGenerator = Provider.GetRequiredService<ISurrogateKeyGenerator>();
        // The removal never reaches the store provider, so any call to it fails the test.
        Store = new TenantStore(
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
        await Connection.DisposeAsync();
    }

    #region Helpers

    private sealed class TestOwnedJobEntity : ISupportOptionalTenantEntity
    {
        [Key]
        public required Guid Id { get; init; }

        public string? TenantId { get; init; }

        public required string Kind { get; init; }
    }

    private sealed class TestOwnedJobModelContributor : IOpenIdModelContributor
    {
        public void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder
                .Entity<TestOwnedJobEntity>()
                .ToTable("TestOwnedJobs")
                .Property(job => job.Id)
                .ValueGeneratedNever();
        }
    }

    private async ValueTask SeedAsync(CancellationToken cancellationToken)
    {
        var keyGenerator = Provider.GetRequiredService<ISurrogateKeyGenerator>();
        DbContext.SeedTenant(keyGenerator, TenantOneId);
        DbContext.SeedTenant(keyGenerator, TenantTwoId);

        foreach (var tenantId in new string?[] { TenantOneId, TenantTwoId, null })
        {
            DbContext
                .Set<TestOwnedJobEntity>()
                .Add(
                    new TestOwnedJobEntity
                    {
                        Id = keyGenerator.CreateKey(),
                        TenantId = tenantId,
                        Kind = $"{tenantId ?? "platform"}-job",
                    }
                );
        }

        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    private async ValueTask<List<string?>> ListOwnersAsync(CancellationToken cancellationToken)
    {
        var jobs = await DbContext.Set<TestOwnedJobEntity>().ToListAsync(cancellationToken);
        return [.. jobs.Select(job => job.TenantId).Order()];
    }

    #endregion

    #region RemoveAsync Tests

    [Fact]
    public async Task RemoveAsync_WhenAPackageContributesAnOptionalTenantEntity_RemovesTheTenantsRowsOnly()
    {
        await SeedAsync(CancellationToken.None);

        var removed = await Store.RemoveAsync(TenantOneId, CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        Assert.True(removed);
        Assert.Equal<string?>([null, TenantTwoId], await ListOwnersAsync(CancellationToken.None));
    }

    #endregion

    #region RemoveFromCellAsync Tests

    [Fact]
    public async Task RemoveFromCellAsync_WhenAPackageContributesAnOptionalTenantEntity_RemovesTheTenantsRowsOnly()
    {
        await SeedAsync(CancellationToken.None);

        var removed = await Store.RemoveFromCellAsync(TenantOneId, CancellationToken.None);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        Assert.True(removed);
        Assert.Equal<string?>([null, TenantTwoId], await ListOwnersAsync(CancellationToken.None));
    }

    #endregion
}
