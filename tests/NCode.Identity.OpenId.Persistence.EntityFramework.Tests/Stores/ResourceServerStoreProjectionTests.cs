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

// Runs on a relational provider, whose executed commands show which tables and columns a projection reads. The scopes
// are a collection, so a page runs one query for the resource servers and one for their scopes.
public sealed class ResourceServerStoreProjectionTests : IAsyncLifetime
{
    private const string TenantId = "tenant-1";

    private SqliteConnection Connection { get; }
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private List<string> ExecutedCommands { get; } = [];
    private ResourceServerStore Store { get; }

    public ResourceServerStoreProjectionTests()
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
        Store = new ResourceServerStore(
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

    private static PersistedResourceServer CreateResourceServer(
        string resourceServerId,
        params PersistedScope[] scopes
    ) =>
        new PersistedResourceServerBuilder
        {
            TenantId = TenantId,
            ResourceServerId = resourceServerId,
            Identifier = $"https://{resourceServerId}.example.com",
            Name = $"Name of {resourceServerId}",
            IsSystem = true,
            IsDisabled = true,
            Settings = JsonElement.Parse("""{"setting":1}"""),
            Scopes = scopes,
            Secrets =
            [
                new PersistedSecretBuilder { SecretId = $"secret-of-{resourceServerId}" }.Build(),
            ],
        }.Build();

    private static PersistedScope CreateScope(string value) =>
        new()
        {
            Value = value,
            Description = $"Description of {value}",
            IsSystem = true,
        };

    private async ValueTask SeedAsync(CancellationToken cancellationToken)
    {
        DbContext.SeedTenant(Provider.GetRequiredService<ISurrogateKeyGenerator>(), TenantId);
        await Store.AddAsync(
            CreateResourceServer("rs-1", CreateScope("write:x"), CreateScope("read:x")),
            cancellationToken
        );
        await Store.AddAsync(CreateResourceServer("rs-2"), cancellationToken);
        await Store.AddAsync(
            CreateResourceServer("rs-3", CreateScope("read:y")),
            cancellationToken
        );
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
        ExecutedCommands.Clear();
    }

    // The table of the resource servers' secrets and the table of every secret both end in this name.
    private void AssertReadsNoSecret()
    {
        Assert.Equal(2, ExecutedCommands.Count);
        Assert.All(ExecutedCommands, command => Assert.DoesNotContain("Secrets\"", command));
        Assert.Empty(DbContext.ChangeTracker.Entries());
    }

    private static void AssertScopes(IReadOnlyCollection<PersistedScope> scopes)
    {
        Assert.Equal(["write:x", "read:x"], scopes.Select(scope => scope.Value));
        Assert.Equal("Description of write:x", scopes.First().Description);
        Assert.All(scopes, scope => Assert.True(scope.IsSystem));
    }

    #endregion

    #region GetSummaryProjectionPageAsync Tests

    [Fact]
    public async Task GetSummaryProjectionPageAsync_WhenResourceServersHoldSecrets_ReturnsThemAndTheirScopesWithoutThem()
    {
        var page = await Store.GetSummaryProjectionPageAsync(
            new PageRequest { Limit = 2 },
            CancellationToken.None
        );

        AssertReadsNoSecret();
        Assert.All(ExecutedCommands, command => Assert.DoesNotContain("SettingsJson", command));
        Assert.NotNull(page.NextCursor);
        Assert.Equal(2, page.Items.Count);
        var projection = page.Items[0];
        Assert.Equal(TenantId, projection.TenantId);
        Assert.Equal("rs-1", projection.ResourceServerId);
        Assert.NotEmpty(projection.ConcurrencyToken);
        Assert.Equal("https://rs-1.example.com", projection.Identifier);
        Assert.Equal("Name of rs-1", projection.Name);
        Assert.True(projection.IsSystem);
        Assert.True(projection.IsDisabled);
        AssertScopes(projection.Scopes);
        Assert.Empty(page.Items[1].Scopes);
    }

    [Fact]
    public async Task GetSummaryProjectionPageAsync_WhenTheListSpansPages_TraversesEveryResourceServerExactlyOnce()
    {
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var page = await Store.GetSummaryProjectionPageAsync(
                new PageRequest { Cursor = cursor, Limit = 2 },
                CancellationToken.None
            );
            seen.AddRange(page.Items.Select(projection => projection.ResourceServerId));
            cursor = page.NextCursor;
        } while (cursor is not null);

        Assert.Equal(["rs-1", "rs-2", "rs-3"], seen);
    }

    #endregion

    #region GetConfigurationProjectionPageAsync Tests

    [Fact]
    public async Task GetConfigurationProjectionPageAsync_WhenResourceServersHoldSecrets_ReturnsTheirConfigurationWithoutThem()
    {
        var page = await Store.GetConfigurationProjectionPageAsync(
            new PageRequest { Limit = 2 },
            CancellationToken.None
        );

        AssertReadsNoSecret();
        Assert.NotNull(page.NextCursor);
        Assert.Equal(2, page.Items.Count);
        var projection = page.Items[0];
        Assert.Equal("rs-1", projection.ResourceServerId);
        Assert.Equal("https://rs-1.example.com", projection.Identifier);
        Assert.Equal("Name of rs-1", projection.Name);
        Assert.True(projection.IsSystem);
        Assert.True(projection.IsDisabled);
        Assert.Equal("""{"setting":1}""", projection.Settings.GetRawText());
        AssertScopes(projection.Scopes);
    }

    #endregion
}
