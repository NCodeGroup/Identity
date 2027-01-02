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

// Runs on a relational provider, whose executed commands show which tables and columns a projection reads.
public sealed class ClientStoreProjectionTests : IAsyncLifetime
{
    private const string TenantId = "tenant-1";
    private const string ResourceServerId = "rs-1";

    private SqliteConnection Connection { get; }
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private List<string> ExecutedCommands { get; } = [];
    private ClientStore Store { get; }

    public ClientStoreProjectionTests()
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
        Store = new ClientStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            Provider.GetRequiredService<ISurrogateKeyGenerator>(),
            TestPageCursorProtector.Instance,
            DbContext,
            TestCryptoServices.CreateResourceIdGenerator()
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

    private static PersistedClient CreateClient(
        string clientId,
        string? resourceServerId = null,
        string? owningNodeType = null,
        string? owningNodeId = null
    ) =>
        new PersistedClientBuilder
        {
            TenantId = TenantId,
            ClientId = clientId,
            IsDisabled = true,
            ResourceServerId = resourceServerId,
            OwningNodeType = owningNodeType,
            OwningNodeId = owningNodeId,
            Settings = JsonElement.Parse("""{"setting":1}"""),
            Secrets = [new PersistedSecretBuilder { SecretId = $"secret-of-{clientId}" }.Build()],
        }.Build();

    private async ValueTask SeedAsync(CancellationToken cancellationToken)
    {
        var keyGenerator = Provider.GetRequiredService<ISurrogateKeyGenerator>();
        DbContext.SeedTenant(keyGenerator, TenantId);

        var resourceServerStore = new ResourceServerStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            keyGenerator,
            TestPageCursorProtector.Instance,
            DbContext
        );
        var resourceServer = new PersistedResourceServerBuilder
        {
            TenantId = TenantId,
            ResourceServerId = ResourceServerId,
        }.Build();
        await resourceServerStore.AddAsync(resourceServer, cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);

        PersistedClient[] clients =
        [
            CreateClient("bound-1", ResourceServerId),
            CreateClient("ordinary"),
            CreateClient("team-1-client", owningNodeType: "team", owningNodeId: "Team-1"),
            CreateClient("bound-2", ResourceServerId),
            CreateClient("team-2-client", owningNodeType: "team", owningNodeId: "team-2"),
            CreateClient("bound-3", ResourceServerId),
        ];
        foreach (var client in clients)
        {
            await Store.AddAsync(client, cancellationToken);
        }

        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
        ExecutedCommands.Clear();
    }

    // The table of the clients' secrets and the table of every secret both end in this name.
    private string AssertReadsNoSecret()
    {
        var command = Assert.Single(ExecutedCommands);
        Assert.DoesNotContain("Secrets\"", command);
        Assert.Empty(DbContext.ChangeTracker.Entries());
        return command;
    }

    #endregion

    #region GetSummaryProjectionPageAsync Tests

    [Fact]
    public async Task GetSummaryProjectionPageAsync_WhenClientsHoldSecrets_ReturnsTheirColumnsWithoutSettingsAndSecrets()
    {
        var page = await Store.GetSummaryProjectionPageAsync(
            new PageRequest { Limit = 3 },
            CancellationToken.None
        );

        Assert.DoesNotContain("SettingsJson", AssertReadsNoSecret());
        Assert.NotNull(page.NextCursor);
        Assert.Equal(3, page.Items.Count);
        var bound = page.Items[0];
        Assert.Equal(TenantId, bound.TenantId);
        Assert.Equal("bound-1", bound.ClientId);
        Assert.NotEmpty(bound.ConcurrencyToken);
        Assert.NotEmpty(bound.PrincipalId);
        Assert.True(bound.IsDisabled);
        Assert.Equal(ResourceServerId, bound.ResourceServerId);
        Assert.Null(bound.OwningNodeType);
        Assert.Null(bound.OwningNodeId);
        var ordinary = page.Items[1];
        Assert.Null(ordinary.ResourceServerId);
        var machineClient = page.Items[2];
        Assert.Equal("team", machineClient.OwningNodeType);
        Assert.Equal("Team-1", machineClient.OwningNodeId);
    }

    [Fact]
    public async Task GetSummaryProjectionPageAsync_WhenTheListSpansPages_TraversesEveryClientExactlyOnce()
    {
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var page = await Store.GetSummaryProjectionPageAsync(
                new PageRequest { Cursor = cursor, Limit = 4 },
                CancellationToken.None
            );
            seen.AddRange(page.Items.Select(projection => projection.ClientId));
            cursor = page.NextCursor;
        } while (cursor is not null);

        Assert.Equal(
            ["bound-1", "ordinary", "team-1-client", "bound-2", "team-2-client", "bound-3"],
            seen
        );
    }

    #endregion

    #region GetSummaryProjectionPageByResourceServerAsync Tests

    [Fact]
    public async Task GetSummaryProjectionPageByResourceServerAsync_WhenOtherClientsExist_ReturnsOnlyTheClientsThatActForIt()
    {
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            ExecutedCommands.Clear();
            var page = await Store.GetSummaryProjectionPageByResourceServerAsync(
                "RS-1",
                new PageRequest { Cursor = cursor, Limit = 2 },
                CancellationToken.None
            );
            Assert.DoesNotContain("SettingsJson", AssertReadsNoSecret());
            seen.AddRange(page.Items.Select(projection => projection.ClientId));
            cursor = page.NextCursor;
        } while (cursor is not null);

        Assert.Equal(["bound-1", "bound-2", "bound-3"], seen);
    }

    #endregion

    #region GetSummaryProjectionPageByOwningNodeAsync Tests

    [Fact]
    public async Task GetSummaryProjectionPageByOwningNodeAsync_WhenOtherClientsExist_ReturnsOnlyTheClientsTheNodeOwns()
    {
        var page = await Store.GetSummaryProjectionPageByOwningNodeAsync(
            "team",
            "TEAM-1",
            new PageRequest { Limit = 10 },
            CancellationToken.None
        );

        Assert.DoesNotContain("SettingsJson", AssertReadsNoSecret());
        Assert.Null(page.NextCursor);
        var projection = Assert.Single(page.Items);
        Assert.Equal("team-1-client", projection.ClientId);
    }

    #endregion

    #region GetConfigurationProjectionPageAsync Tests

    [Fact]
    public async Task GetConfigurationProjectionPageAsync_WhenClientsHoldSecrets_ReturnsTheirConfigurationWithoutThem()
    {
        var page = await Store.GetConfigurationProjectionPageAsync(
            new PageRequest { Limit = 3 },
            CancellationToken.None
        );

        AssertReadsNoSecret();
        Assert.NotNull(page.NextCursor);
        Assert.Equal(3, page.Items.Count);
        var bound = page.Items[0];
        Assert.Equal("bound-1", bound.ClientId);
        Assert.True(bound.IsDisabled);
        Assert.Equal(ResourceServerId, bound.ResourceServerId);
        Assert.Null(bound.OwningNodeType);
        Assert.Equal("""{"setting":1}""", bound.Settings.GetRawText());
        var machineClient = page.Items[2];
        Assert.Equal("team", machineClient.OwningNodeType);
        Assert.Null(machineClient.ResourceServerId);
    }

    #endregion
}
