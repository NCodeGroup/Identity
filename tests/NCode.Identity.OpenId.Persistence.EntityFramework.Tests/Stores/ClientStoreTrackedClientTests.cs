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

// The stores of one unit of work share its change tracker, so a read or a secret write of a client meets the client
// that another store tracked for a row of its own. The store loads what that client lacks before it uses it.
public sealed class ClientStoreTrackedClientTests : IAsyncLifetime
{
    private const string TenantId = "tenant-1";
    private const string ClientId = "client-1";
    private const string BoundResourceServerId = "rs-bound";
    private const string GrantedResourceServerId = "rs-granted";
    private const string SecretId = "secret-1";

    private SqliteConnection Connection { get; }
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private List<string> ExecutedCommands { get; } = [];
    private ClientGrantStore ClientGrantStore { get; }
    private ClientStore Store { get; }

    public ClientStoreTrackedClientTests()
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
        ClientGrantStore = new ClientGrantStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            keyGenerator,
            TestPageCursorProtector.Instance,
            DbContext
        );
        Store = new ClientStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            keyGenerator,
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

    private static PersistedSecret CreateSecret(string secretId) =>
        new PersistedSecretBuilder { SecretId = secretId }.Build();

    private static PersistedClient CreateClient(string clientId) =>
        new PersistedClientBuilder
        {
            TenantId = TenantId,
            ClientId = clientId,
            ResourceServerId = BoundResourceServerId,
            Secrets = [CreateSecret($"{clientId}-{SecretId}")],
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
        foreach (var resourceServerId in new[] { BoundResourceServerId, GrantedResourceServerId })
        {
            var resourceServer = new PersistedResourceServerBuilder
            {
                TenantId = TenantId,
                ResourceServerId = resourceServerId,
                Identifier = $"https://{resourceServerId}.example.com",
            }.Build();
            await resourceServerStore.AddAsync(resourceServer, cancellationToken);
        }

        await DbContext.SaveChangesAsync(cancellationToken);

        await Store.AddAsync(CreateClient(ClientId), cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);

        var clientGrant = new PersistedClientGrant
        {
            TenantId = TenantId,
            ClientId = ClientId,
            ResourceServerId = GrantedResourceServerId,
            ConcurrencyToken = string.Empty,
            Scopes = ["read:x"],
        };
        await ClientGrantStore.AddAsync(clientGrant, cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    // A client grant is read with its client, whose resource server and secrets stay behind.
    private async ValueTask TrackTheClientAsync(CancellationToken cancellationToken)
    {
        var clientGrant = await ClientGrantStore.GetOrDefaultAsync(
            ClientId,
            GrantedResourceServerId,
            cancellationToken
        );
        Assert.NotNull(clientGrant);
    }

    #endregion

    #region GetOrDefaultAsync Tests

    [Fact]
    public async Task GetOrDefaultAsync_WhenAnotherStoreTrackedTheClient_ReadsItWhole()
    {
        await TrackTheClientAsync(CancellationToken.None);

        var client = await Store.GetOrDefaultAsync(ClientId, CancellationToken.None);

        Assert.NotNull(client);
        Assert.Equal(
            [$"{ClientId}-{SecretId}"],
            client.Secrets.Value.Select(secret => secret.SecretId)
        );
        Assert.Equal(BoundResourceServerId, client.ResourceServerId);
        Assert.Equal(TenantId, client.TenantId);
    }

    [Fact]
    public async Task GetOrDefaultAsync_WhenTheClientWasAddedInTheUnitOfWork_ReadsWhatItHolds()
    {
        await Store.AddAsync(CreateClient("client-2"), CancellationToken.None);
        ExecutedCommands.Clear();

        var client = await Store.GetOrDefaultAsync("client-2", CancellationToken.None);

        Assert.NotNull(client);
        Assert.Equal(
            [$"client-2-{SecretId}"],
            client.Secrets.Value.Select(secret => secret.SecretId)
        );
        Assert.Equal(BoundResourceServerId, client.ResourceServerId);
        Assert.Empty(ExecutedCommands);
    }

    #endregion

    #region GetSecretsOrDefaultAsync Tests

    [Fact]
    public async Task GetSecretsOrDefaultAsync_WhenAnotherStoreTrackedTheClient_ReadsEverySecret()
    {
        await TrackTheClientAsync(CancellationToken.None);

        var secrets = await Store.GetSecretsOrDefaultAsync(ClientId, CancellationToken.None);

        Assert.NotNull(secrets);
        Assert.Equal([$"{ClientId}-{SecretId}"], secrets.Value.Select(secret => secret.SecretId));
    }

    #endregion

    #region AddSecretAsync Tests

    [Fact]
    public async Task AddSecretAsync_WhenAnotherStoreTrackedTheClient_RefusesATakenIdentifier()
    {
        await TrackTheClientAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Store.AddSecretAsync(
                ClientId,
                CreateSecret($"{ClientId}-{SecretId}"),
                CancellationToken.None
            )
        );
    }

    #endregion

    #region RemoveSecretAsync Tests

    [Fact]
    public async Task RemoveSecretAsync_WhenAnotherStoreTrackedTheClient_RemovesTheSecret()
    {
        await TrackTheClientAsync(CancellationToken.None);

        var removed = await Store.RemoveSecretAsync(
            ClientId,
            $"{ClientId}-{SecretId}",
            CancellationToken.None
        );
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        Assert.True(removed);
        var secrets = await Store.GetSecretsOrDefaultAsync(ClientId, CancellationToken.None);
        Assert.NotNull(secrets);
        Assert.Empty(secrets.Value);
    }

    #endregion

    #region RemoveAsync Tests

    [Fact]
    public async Task RemoveAsync_WhenAnotherStoreTrackedTheClient_RemovesItsSecretsWithIt()
    {
        await TrackTheClientAsync(CancellationToken.None);

        var removed = await Store.RemoveAsync(ClientId, CancellationToken.None);
        var exception = await Record.ExceptionAsync(() => DbContext.SaveChangesAsync());
        var remaining = await DbContext.Secrets.AsNoTracking().CountAsync();

        Assert.True(removed);
        Assert.Null(exception);
        Assert.Equal(0, remaining);
    }

    #endregion
}
