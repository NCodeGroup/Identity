// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Stores;

// The stores of one unit of work share its change tracker, so a read or a write of a resource server meets the one that
// another store tracked for a row of its own. The store loads what that resource server lacks before it uses it.
public sealed class ResourceServerStoreTrackedResourceServerTests : IAsyncLifetime
{
    private const string TenantId = "tenant-1";
    private const string ClientId = "client-1";
    private const string ResourceServerId = "rs-1";
    private const string Identifier = "https://rs-1.example.com";
    private const string ScopeValue = "read:x";
    private const string SecretId = "secret-1";

    private SqliteConnection Connection { get; }
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private List<string> ExecutedCommands { get; } = [];
    private ClientStore ClientStore { get; }
    private ResourceServerStore Store { get; }

    public ResourceServerStoreTrackedResourceServerTests()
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
        var keyGenerator = Provider.GetRequiredService<ISurrogateKeyGenerator>();
        ClientStore = new ClientStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            keyGenerator,
            TestPageCursorProtector.Instance,
            DbContext,
            TestCryptoServices.CreateResourceIdGenerator()
        );
        Store = new ResourceServerStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            keyGenerator,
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

    private static PersistedSecret CreateSecret(string secretId) =>
        new PersistedSecretBuilder { SecretId = secretId }.Build();

    private static PersistedScope CreateScope() =>
        new()
        {
            Value = ScopeValue,
            Description = null,
            IsSystem = false,
        };

    private static PersistedResourceServer CreateResourceServer(string resourceServerId) =>
        new PersistedResourceServerBuilder
        {
            TenantId = TenantId,
            ResourceServerId = resourceServerId,
            Identifier = $"https://{resourceServerId}.example.com",
            Scopes = [CreateScope()],
            Secrets = [CreateSecret($"{resourceServerId}-{SecretId}")],
        }.Build();

    private async ValueTask SeedAsync(CancellationToken cancellationToken)
    {
        DbContext.SeedTenant(Provider.GetRequiredService<ISurrogateKeyGenerator>(), TenantId);

        await Store.AddAsync(CreateResourceServer(ResourceServerId), cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);

        var client = new PersistedClientBuilder
        {
            TenantId = TenantId,
            ClientId = ClientId,
            ResourceServerId = ResourceServerId,
        }.Build();
        await ClientStore.AddAsync(client, cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    // A client is read with the resource server it acts for, whose scopes and secrets stay behind.
    private async ValueTask TrackTheResourceServerAsync(CancellationToken cancellationToken)
    {
        var client = await ClientStore.GetOrDefaultAsync(ClientId, cancellationToken);
        Assert.NotNull(client);
    }

    private static void AssertIsWhole(PersistedResourceServer? resourceServer)
    {
        Assert.NotNull(resourceServer);
        Assert.Equal(
            [$"{resourceServer.ResourceServerId}-{SecretId}"],
            resourceServer.Secrets.Value.Select(secret => secret.SecretId)
        );
        Assert.Equal([ScopeValue], resourceServer.Scopes.Select(scope => scope.Value));
        Assert.Equal(TenantId, resourceServer.TenantId);
    }

    #endregion

    #region GetOrDefaultAsync Tests

    [Fact]
    public async Task GetOrDefaultAsync_WhenAnotherStoreTrackedTheResourceServer_ReadsItWhole()
    {
        await TrackTheResourceServerAsync(CancellationToken.None);

        var resourceServer = await Store.GetOrDefaultAsync(
            ResourceServerId,
            CancellationToken.None
        );

        AssertIsWhole(resourceServer);
    }

    [Fact]
    public async Task GetOrDefaultAsync_WhenTheResourceServerWasAddedInTheUnitOfWork_ReadsWhatItHolds()
    {
        await Store.AddAsync(CreateResourceServer("rs-2"), CancellationToken.None);
        ExecutedCommands.Clear();

        var resourceServer = await Store.GetOrDefaultAsync("rs-2", CancellationToken.None);

        AssertIsWhole(resourceServer);
        Assert.Empty(ExecutedCommands);
    }

    #endregion

    #region GetByIdentifierOrDefaultAsync Tests

    [Fact]
    public async Task GetByIdentifierOrDefaultAsync_WhenAnotherStoreTrackedTheResourceServer_ReadsItWhole()
    {
        await TrackTheResourceServerAsync(CancellationToken.None);

        var resourceServer = await Store.GetByIdentifierOrDefaultAsync(
            Identifier,
            CancellationToken.None
        );

        AssertIsWhole(resourceServer);
    }

    #endregion

    #region AddScopeAsync Tests

    [Fact]
    public async Task AddScopeAsync_WhenAnotherStoreTrackedTheResourceServer_RefusesATakenValue()
    {
        await TrackTheResourceServerAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Store.AddScopeAsync(ResourceServerId, CreateScope(), CancellationToken.None)
        );
    }

    #endregion

    #region AddSecretAsync Tests

    [Fact]
    public async Task AddSecretAsync_WhenAnotherStoreTrackedTheResourceServer_RefusesATakenIdentifier()
    {
        await TrackTheResourceServerAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Store.AddSecretAsync(
                ResourceServerId,
                CreateSecret($"{ResourceServerId}-{SecretId}"),
                CancellationToken.None
            )
        );
    }

    #endregion

    #region RemoveSecretAsync Tests

    [Fact]
    public async Task RemoveSecretAsync_WhenAnotherStoreTrackedTheResourceServer_RemovesTheSecret()
    {
        await TrackTheResourceServerAsync(CancellationToken.None);

        var removed = await Store.RemoveSecretAsync(
            ResourceServerId,
            $"{ResourceServerId}-{SecretId}",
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

    #endregion
}
