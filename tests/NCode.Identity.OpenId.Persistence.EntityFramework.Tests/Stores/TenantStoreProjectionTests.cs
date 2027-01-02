// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Stores;

// Runs on a relational provider, whose executed commands show which tables a projection reads.
public sealed class TenantStoreProjectionTests : IAsyncLifetime
{
    private SqliteConnection Connection { get; }
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private List<string> ExecutedCommands { get; } = [];
    private TenantStore Store { get; }

    public TenantStoreProjectionTests()
    {
        Connection = new SqliteConnection("DataSource=:memory:");
        Connection.Open();

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddTestOpenIdDbContext(options =>
            options
                .UseSqlite(Connection)
                .LogTo(ExecutedCommands.Add, [RelationalEventId.CommandExecuted])
        );
        Provider = serviceCollection.BuildServiceProvider();

        DbContext = Provider.GetRequiredService<OpenIdDbContext>();
        DbContext.Database.EnsureCreated();
        Store = new TenantStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            Provider.GetRequiredService<ISurrogateKeyGenerator>(),
            TestPageCursorProtector.Instance,
            DbContext
        );
    }

    public Task InitializeAsync() => SeedAsync(CancellationToken.None).AsTask();

    public async Task DisposeAsync()
    {
        await DbContext.DisposeAsync();
        await Provider.DisposeAsync();
        await Connection.DisposeAsync();
    }

    #region Helpers

    private static PersistedTenant CreateTenant(string tenantId, string teamId) =>
        new PersistedTenantBuilder
        {
            TenantId = tenantId,
            TeamId = teamId,
            Issuer = $"https://{tenantId}.example.com",
            MtlsEndpointAliasAuthority = $"https://{tenantId}.mtls.example.com",
            IsDisabled = true,
            DisplayName = $"Display of {tenantId}",
            Settings = JsonElement.Parse("""{"setting":1}"""),
            Secrets = [new PersistedSecretBuilder { SecretId = $"secret-of-{tenantId}" }.Build()],
        }.Build();

    private async ValueTask SeedAsync(CancellationToken cancellationToken)
    {
        var keyGenerator = Provider.GetRequiredService<ISurrogateKeyGenerator>();
        DbContext.SeedTeam(keyGenerator, "team-a");
        DbContext.SeedTeam(keyGenerator, "team-b");
        await Store.AddAsync(CreateTenant("a-tenant-1", "team-a"), cancellationToken);
        await Store.AddAsync(CreateTenant("b-tenant-1", "team-b"), cancellationToken);
        await Store.AddAsync(CreateTenant("a-tenant-2", "team-a"), cancellationToken);
        await Store.AddAsync(CreateTenant("a-tenant-3", "team-a"), cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
        ExecutedCommands.Clear();
    }

    // The table of the tenants' secrets and the table of every secret both end in this name.
    private void AssertReadsNoSecret()
    {
        Assert.DoesNotContain("Secrets\"", Assert.Single(ExecutedCommands));
        Assert.Empty(DbContext.ChangeTracker.Entries());
    }

    #endregion

    #region GetSummaryProjectionPageAsync Tests

    [Fact]
    public async Task GetSummaryProjectionPageAsync_WhenTenantsHoldSecrets_ReturnsTheirColumnsWithoutThem()
    {
        var page = await Store.GetSummaryProjectionPageAsync(
            new PageRequest { Limit = 1 },
            CancellationToken.None
        );

        AssertReadsNoSecret();
        Assert.NotNull(page.NextCursor);
        var projection = Assert.Single(page.Items);
        Assert.Equal("a-tenant-1", projection.TenantId);
        Assert.Equal("team-a", projection.TeamId);
        Assert.NotEmpty(projection.ConcurrencyToken);
        Assert.Equal("https://a-tenant-1.example.com", projection.Issuer);
        Assert.Equal("https://a-tenant-1.mtls.example.com", projection.MtlsEndpointAliasAuthority);
        Assert.True(projection.IsDisabled);
        Assert.Equal("Display of a-tenant-1", projection.DisplayName);
        Assert.Equal("""{"setting":1}""", projection.Settings.GetRawText());
    }

    [Fact]
    public async Task GetSummaryProjectionPageAsync_WhenTheListSpansPages_TraversesEveryTenantExactlyOnce()
    {
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var page = await Store.GetSummaryProjectionPageAsync(
                new PageRequest { Cursor = cursor, Limit = 3 },
                CancellationToken.None
            );
            seen.AddRange(page.Items.Select(projection => projection.TenantId));
            cursor = page.NextCursor;
        } while (cursor is not null);

        Assert.Equal(["a-tenant-1", "b-tenant-1", "a-tenant-2", "a-tenant-3"], seen);
    }

    [Fact]
    public async Task GetSummaryProjectionPageAsync_WithATeam_ReturnsOnlyItsTenants()
    {
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            ExecutedCommands.Clear();
            var page = await Store.GetSummaryProjectionPageAsync(
                "TEAM-A",
                new PageRequest { Cursor = cursor, Limit = 2 },
                CancellationToken.None
            );
            AssertReadsNoSecret();
            Assert.All(page.Items, projection => Assert.Equal("team-a", projection.TeamId));
            seen.AddRange(page.Items.Select(projection => projection.TenantId));
            cursor = page.NextCursor;
        } while (cursor is not null);

        Assert.Equal(["a-tenant-1", "a-tenant-2", "a-tenant-3"], seen);
    }

    #endregion

    #region GetSummaryProjectionsAsync Tests

    [Fact]
    public async Task GetSummaryProjectionsAsync_WhenAnIdentifierHasNoTenant_ReturnsTheOtherTenantsOrdered()
    {
        var projections = await Store.GetSummaryProjectionsAsync(
            ["A-TENANT-2", "missing-tenant", "b-tenant-1"],
            CancellationToken.None
        );

        AssertReadsNoSecret();
        Assert.Equal(
            ["b-tenant-1", "a-tenant-2"],
            projections.Select(projection => projection.TenantId)
        );
        Assert.Equal(["team-b", "team-a"], projections.Select(projection => projection.TeamId));
    }

    [Fact]
    public async Task GetSummaryProjectionsAsync_WhenNoIdentifierIsGiven_QueriesNothing()
    {
        var projections = await Store.GetSummaryProjectionsAsync([], CancellationToken.None);

        Assert.Empty(projections);
        Assert.Empty(ExecutedCommands);
    }

    #endregion
}
