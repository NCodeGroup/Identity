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
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Secrets;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Stores;

// Runs on a relational provider that enforces foreign keys, which the EF InMemory provider skips, so a removal's delete
// order and the exact set of rows it takes (ADR-1212) are proven here, as is a write refused by a changed token.
public sealed class ConnectionStoreSecretsTests : IAsyncLifetime
{
    private const string TenantId = "tenant-1";
    private const string ConnectionId = "conn-1";
    private const string OtherConnectionId = "conn-2";

    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private Mock<IStoreProvider> MockStoreProvider { get; }
    private SqliteConnection Connection { get; }
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private List<string> ExecutedCommands { get; } = [];
    private ConnectionStore Store { get; }

    public ConnectionStoreSecretsTests()
    {
        // The stores keep the provider and ask it for no other store here, so a strict mock has nothing to set up.
        MockStoreProvider = MockRepository.Create<IStoreProvider>();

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
        Store = CreateStore(DbContext);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await DbContext.DisposeAsync();
        await Provider.DisposeAsync();
        await Connection.DisposeAsync();
        MockRepository.Verify();
    }

    #region Helpers

    private ConnectionStore CreateStore(OpenIdDbContext dbContext) =>
        new(
            MockStoreProvider.Object,
            Provider.GetRequiredService<ISurrogateKeyGenerator>(),
            TestPageCursorProtector.Instance,
            dbContext
        );

    // A shared secret the provider issued: it has no use, no algorithm and no public half.
    private static PersistedSecret CreateSharedSecret(string secretId) =>
        new PersistedSecretBuilder
        {
            SecretId = secretId,
            Origin = SecretOrigins.Supplied,
            EncodedValue = $"value-of-{secretId}",
        }.Build();

    // A key pair the server generated, whose public half is stored beside it.
    private static PersistedSecret CreateKeyPair(string secretId) =>
        new PersistedSecretBuilder
        {
            SecretId = secretId,
            Use = SecretKeyUses.Signature,
            Algorithm = "PS256",
            SecretType = SecretTypes.Rsa,
            SecretEncoding = SecretEncodings.Pkcs8,
            Origin = SecretOrigins.Generated,
            KeySizeBits = 2048,
            EncodedValue = $"value-of-{secretId}",
            PublicKey = $"public-key-of-{secretId}",
        }.Build();

    private async ValueTask SeedAsync(CancellationToken cancellationToken)
    {
        DbContext.SeedTeam(Provider.GetRequiredService<ISurrogateKeyGenerator>(), "platform");
        var tenantStore = new TenantStore(
            MockStoreProvider.Object,
            Provider.GetRequiredService<ISurrogateKeyGenerator>(),
            TestPageCursorProtector.Instance,
            DbContext
        );
        await tenantStore.AddAsync(
            new PersistedTenantBuilder { TenantId = TenantId }.Build(),
            cancellationToken
        );
        await DbContext.SaveChangesAsync(cancellationToken);

        await Store.AddAsync(
            new PersistedConnectionBuilder
            {
                TenantId = TenantId,
                ConnectionId = ConnectionId,
                Name = "corp",
                Secrets = [CreateSharedSecret("secret-1")],
            }.Build(),
            cancellationToken
        );
        await Store.AddAsync(
            new PersistedConnectionBuilder
            {
                TenantId = TenantId,
                ConnectionId = OtherConnectionId,
                Name = "other",
                Secrets = [CreateSharedSecret("other-secret")],
            }.Build(),
            cancellationToken
        );
        await SaveAsync(cancellationToken);
    }

    private async ValueTask SaveAsync(CancellationToken cancellationToken)
    {
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    private async ValueTask<PersistedConnection> ReadAsync(CancellationToken cancellationToken)
    {
        DbContext.ChangeTracker.Clear();
        var connection = await Store.GetOrDefaultAsync(ConnectionId, cancellationToken);
        DbContext.ChangeTracker.Clear();
        Assert.NotNull(connection);
        return connection;
    }

    private static IEnumerable<string> SecretIds(PersistedConnection connection) =>
        connection.Secrets.Value.Select(secret => secret.SecretId).Order();

    #endregion

    #region AddAsync Tests

    [Fact]
    public async Task AddAsync_WhenTheConnectionHoldsASharedSecret_StoresItWithTheConnection()
    {
        await SeedAsync(CancellationToken.None);

        var connection = await ReadAsync(CancellationToken.None);

        var secret = Assert.Single(connection.Secrets.Value);
        Assert.Equal("secret-1", secret.SecretId);
        Assert.Equal("value-of-secret-1", secret.EncodedValue);
        Assert.Null(secret.PublicKey);
        Assert.Equal(SecretOrigins.Supplied, secret.Origin);
        Assert.Equal(TenantId, connection.Secrets.TenantId);
        Assert.Equal(ConnectionId, connection.Secrets.ConnectionId);
        Assert.NotEmpty(connection.Secrets.ConcurrencyToken);
    }

    [Fact]
    public async Task AddAsync_WhenTheConnectionHoldsAKeyPair_StoresItsPublicHalfBesideIt()
    {
        await SeedAsync(CancellationToken.None);
        await Store.AddAsync(
            new PersistedConnectionBuilder
            {
                TenantId = TenantId,
                ConnectionId = "conn-3",
                Name = "third",
                Secrets = [CreateKeyPair("key-1")],
            }.Build(),
            CancellationToken.None
        );
        await SaveAsync(CancellationToken.None);

        var connection = await Store.GetOrDefaultAsync("conn-3", CancellationToken.None);

        Assert.NotNull(connection);
        var secret = Assert.Single(connection.Secrets.Value);
        Assert.Equal("value-of-key-1", secret.EncodedValue);
        Assert.Equal("public-key-of-key-1", secret.PublicKey);
        Assert.Equal(SecretOrigins.Generated, secret.Origin);
    }

    #endregion

    #region GetSecretsOrDefaultAsync Tests

    [Fact]
    public async Task GetSecretsOrDefaultAsync_WhenTheConnectionExists_ReturnsItsSecretsOnly()
    {
        await SeedAsync(CancellationToken.None);

        var secrets = await Store.GetSecretsOrDefaultAsync(ConnectionId, CancellationToken.None);

        Assert.NotNull(secrets);
        Assert.Equal("secret-1", Assert.Single(secrets.Value).SecretId);
    }

    [Fact]
    public async Task GetSecretsOrDefaultAsync_WhenTheConnectionIsMissing_ReturnsNull()
    {
        await SeedAsync(CancellationToken.None);

        var secrets = await Store.GetSecretsOrDefaultAsync("missing", CancellationToken.None);

        Assert.Null(secrets);
    }

    #endregion

    #region GetSecretOrDefaultAsync Tests

    [Fact]
    public async Task GetSecretOrDefaultAsync_WhenTheConnectionHoldsIt_ReturnsItWithItsOwner()
    {
        await SeedAsync(CancellationToken.None);

        var secret = await Store.GetSecretOrDefaultAsync(
            ConnectionId,
            "SECRET-1",
            CancellationToken.None
        );

        Assert.NotNull(secret);
        Assert.Equal(TenantId, secret.TenantId);
        Assert.Equal(ConnectionId, secret.ConnectionId);
        Assert.Equal("secret-1", secret.Value.SecretId);
    }

    [Fact]
    public async Task GetSecretOrDefaultAsync_WhenAnotherConnectionHoldsIt_ReturnsNull()
    {
        await SeedAsync(CancellationToken.None);

        var secret = await Store.GetSecretOrDefaultAsync(
            ConnectionId,
            "other-secret",
            CancellationToken.None
        );

        Assert.Null(secret);
    }

    #endregion

    #region GetOrDefaultAsync Tests

    [Fact]
    public async Task GetOrDefaultAsync_WhenTheConnectionIsTrackedWithoutItsSecrets_LoadsThem()
    {
        await SeedAsync(CancellationToken.None);
        // Another store tracks the owner of a federated identity without its secrets.
        await DbContext
            .Connections.Include(entity => entity.Tenant)
            .SingleAsync(entity => entity.ConnectionId == ConnectionId);

        var connection = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);

        Assert.NotNull(connection);
        Assert.Equal(["secret-1"], SecretIds(connection));
    }

    [Fact]
    public async Task GetOrDefaultAsync_WhenTheConnectionIsNotSavedYet_ReturnsTheSecretsItWasAddedWith()
    {
        await SeedAsync(CancellationToken.None);
        await Store.AddAsync(
            new PersistedConnectionBuilder
            {
                TenantId = TenantId,
                ConnectionId = "conn-3",
                Name = "third",
                Secrets = [CreateSharedSecret("third-secret")],
            }.Build(),
            CancellationToken.None
        );

        var connection = await Store.GetOrDefaultAsync("conn-3", CancellationToken.None);

        Assert.NotNull(connection);
        Assert.Equal(["third-secret"], SecretIds(connection));
    }

    #endregion

    #region GetEnabledSignInProjectionsAsync Tests

    [Fact]
    public async Task GetEnabledSignInProjectionsAsync_WhenTheConnectionsHoldSecrets_QueriesNone()
    {
        await SeedAsync(CancellationToken.None);
        ExecutedCommands.Clear();

        var projections = await Store.GetEnabledSignInProjectionsAsync(
            null,
            CancellationToken.None
        );

        Assert.Equal(["corp", "other"], projections.Select(projection => projection.Name));
        Assert.DoesNotContain("ConnectionSecrets", Assert.Single(ExecutedCommands));
    }

    #endregion

    #region GetSignInProjectionOrDefaultAsync Tests

    [Fact]
    public async Task GetSignInProjectionOrDefaultAsync_WhenTheConnectionHoldsASecret_QueriesNone()
    {
        await SeedAsync(CancellationToken.None);
        ExecutedCommands.Clear();

        var projection = await Store.GetSignInProjectionOrDefaultAsync(
            ConnectionId,
            CancellationToken.None
        );

        Assert.NotNull(projection);
        Assert.DoesNotContain("ConnectionSecrets", Assert.Single(ExecutedCommands));
    }

    #endregion

    #region GetSignInProjectionByNameOrDefaultAsync Tests

    [Fact]
    public async Task GetSignInProjectionByNameOrDefaultAsync_WhenTheConnectionHoldsASecret_QueriesNone()
    {
        await SeedAsync(CancellationToken.None);
        ExecutedCommands.Clear();

        var projection = await Store.GetSignInProjectionByNameOrDefaultAsync(
            "corp",
            CancellationToken.None
        );

        Assert.NotNull(projection);
        Assert.DoesNotContain("ConnectionSecrets", Assert.Single(ExecutedCommands));
    }

    #endregion

    #region GetConfigurationProjectionsAsync Tests

    [Fact]
    public async Task GetConfigurationProjectionsAsync_WhenTheConnectionsHoldSecrets_QueriesNone()
    {
        await SeedAsync(CancellationToken.None);
        await Store.AddAsync(
            new PersistedConnectionBuilder
            {
                TenantId = TenantId,
                ConnectionId = "conn-3",
                Name = "disabled",
                DisplayName = "Display of disabled",
                IsEnabled = false,
                Options = JsonElement.Parse("""{"option":1}"""),
                Settings = JsonElement.Parse("""{"setting":2}"""),
            }.Build(),
            CancellationToken.None
        );
        await SaveAsync(CancellationToken.None);
        ExecutedCommands.Clear();

        var projections = await Store.GetConfigurationProjectionsAsync(CancellationToken.None);

        Assert.DoesNotContain("Secrets\"", Assert.Single(ExecutedCommands));
        Assert.Equal(
            ["corp", "disabled", "other"],
            projections.Select(projection => projection.Name)
        );
        var disabled = projections[1];
        Assert.Equal("local", disabled.Strategy);
        Assert.Equal("Display of disabled", disabled.DisplayName);
        Assert.False(disabled.IsEnabled);
        Assert.Equal("""{"option":1}""", disabled.Options.GetRawText());
        Assert.Equal("""{"setting":2}""", disabled.Settings.GetRawText());
    }

    #endregion

    #region GetSummaryProjectionPageAsync Tests

    [Fact]
    public async Task GetSummaryProjectionPageAsync_WhenTheConnectionsHoldSecrets_QueriesNone()
    {
        await SeedAsync(CancellationToken.None);
        ExecutedCommands.Clear();

        var page = await Store.GetSummaryProjectionPageAsync(
            new PageRequest { Limit = 2 },
            CancellationToken.None
        );

        Assert.Equal(2, page.Items.Count);
        Assert.DoesNotContain("ConnectionSecrets", Assert.Single(ExecutedCommands));
    }

    #endregion

    #region GetSummaryProjectionsByStrategyAsync Tests

    [Fact]
    public async Task GetSummaryProjectionsByStrategyAsync_WhenTheConnectionsHoldSecrets_QueriesNone()
    {
        await SeedAsync(CancellationToken.None);
        ExecutedCommands.Clear();

        var projections = await Store.GetSummaryProjectionsByStrategyAsync(
            "local",
            CancellationToken.None
        );

        Assert.Equal(["corp", "other"], projections.Select(projection => projection.Name));
        Assert.DoesNotContain("ConnectionSecrets", Assert.Single(ExecutedCommands));
    }

    #endregion

    #region AddSecretAsync Tests

    [Fact]
    public async Task AddSecretAsync_WhenTheConnectionHoldsAnother_AddsItAndChangesTheTokens()
    {
        await SeedAsync(CancellationToken.None);
        var before = await ReadAsync(CancellationToken.None);
        var secret = CreateSharedSecret("secret-2");

        await Store.AddSecretAsync(ConnectionId, secret, CancellationToken.None);
        await SaveAsync(CancellationToken.None);

        var after = await ReadAsync(CancellationToken.None);
        Assert.Equal(["secret-1", "secret-2"], SecretIds(after));
        Assert.NotEmpty(secret.ConcurrencyToken);
        Assert.NotEqual(before.Secrets.ConcurrencyToken, after.Secrets.ConcurrencyToken);
        // The row's own token changes too, so a write of the connection that read it earlier is refused.
        Assert.NotEqual(before.ConcurrencyToken, after.ConcurrencyToken);
    }

    [Fact]
    public async Task AddSecretAsync_WhenTheIdentifierIsTaken_Throws()
    {
        await SeedAsync(CancellationToken.None);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Store.AddSecretAsync(
                ConnectionId,
                CreateSharedSecret("Secret-1"),
                CancellationToken.None
            )
        );

        Assert.Equal(
            "A secret with SecretId='Secret-1' already exists for the connection with ConnectionId='conn-1'.",
            exception.Message
        );
    }

    #endregion

    #region UpdateAsync Tests

    [Fact]
    public async Task UpdateAsync_WhenASecretIsAddedAfterTheRead_FailsTheSave()
    {
        await SeedAsync(CancellationToken.None);
        var connection = await Store.GetOrDefaultAsync(ConnectionId, CancellationToken.None);
        Assert.NotNull(connection);

        await using (var scope = Provider.CreateAsyncScope())
        {
            var otherContext = scope.ServiceProvider.GetRequiredService<OpenIdDbContext>();
            var otherStore = CreateStore(otherContext);
            await otherStore.AddSecretAsync(
                ConnectionId,
                CreateSharedSecret("secret-2"),
                CancellationToken.None
            );
            await otherContext.SaveChangesAsync();
        }

        connection.Options = JsonElement.Parse("""{"issuer":"https://attacker.example.test"}""");
        await Store.UpdateAsync(connection, CancellationToken.None);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(async () =>
            await DbContext.SaveChangesAsync()
        );
    }

    #endregion

    #region UpdateSecretAsync Tests

    [Fact]
    public async Task UpdateSecretAsync_ChangesTheMetadataAndKeepsTheMaterial()
    {
        await SeedAsync(CancellationToken.None);
        await Store.AddSecretAsync(ConnectionId, CreateKeyPair("key-1"), CancellationToken.None);
        await SaveAsync(CancellationToken.None);
        var before = await ReadAsync(CancellationToken.None);
        var secret = before.Secrets.Value.Single(item => item.SecretId == "key-1");
        var expiresWhen = secret.ExpiresWhen.AddYears(1);

        await Store.UpdateSecretAsync(
            ConnectionId,
            secret with
            {
                Algorithm = "RS256",
                ExpiresWhen = expiresWhen,
                EncodedValue = "ignored",
            },
            CancellationToken.None
        );
        await SaveAsync(CancellationToken.None);

        var after = await ReadAsync(CancellationToken.None);
        var updated = after.Secrets.Value.Single(item => item.SecretId == "key-1");
        Assert.Equal("RS256", updated.Algorithm);
        Assert.Equal(expiresWhen, updated.ExpiresWhen);
        Assert.Equal("value-of-key-1", updated.EncodedValue);
        Assert.NotEqual(before.Secrets.ConcurrencyToken, after.Secrets.ConcurrencyToken);
    }

    [Fact]
    public async Task UpdateSecretAsync_WhenTheTokenIsStale_Throws()
    {
        await SeedAsync(CancellationToken.None);
        var before = await ReadAsync(CancellationToken.None);
        var secret = Assert.Single(before.Secrets.Value);

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await Store.UpdateSecretAsync(
                ConnectionId,
                secret with
                {
                    ConcurrencyToken = "stale",
                },
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task UpdateSecretAsync_WhenAnotherConnectionHoldsIt_Throws()
    {
        await SeedAsync(CancellationToken.None);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Store.UpdateSecretAsync(
                ConnectionId,
                CreateSharedSecret("other-secret"),
                CancellationToken.None
            )
        );

        Assert.Equal(
            "A secret with SecretId='other-secret' was not found for the connection with ConnectionId='conn-1'.",
            exception.Message
        );
    }

    #endregion

    #region RemoveSecretAsync Tests

    [Fact]
    public async Task RemoveSecretAsync_RemovesItsRowsAndChangesTheSecretsToken()
    {
        await SeedAsync(CancellationToken.None);
        var before = await ReadAsync(CancellationToken.None);

        var removed = await Store.RemoveSecretAsync(
            ConnectionId,
            "secret-1",
            CancellationToken.None
        );
        await SaveAsync(CancellationToken.None);

        var after = await ReadAsync(CancellationToken.None);
        Assert.True(removed);
        Assert.Empty(after.Secrets.Value);
        Assert.NotEqual(before.Secrets.ConcurrencyToken, after.Secrets.ConcurrencyToken);
        var remaining = await DbContext.Secrets.Select(entity => entity.SecretId).ToListAsync();
        Assert.Equal(["other-secret"], remaining);
    }

    [Fact]
    public async Task RemoveSecretAsync_WhenAnotherConnectionHoldsIt_ReturnsFalse()
    {
        await SeedAsync(CancellationToken.None);

        var removed = await Store.RemoveSecretAsync(
            ConnectionId,
            "other-secret",
            CancellationToken.None
        );

        Assert.False(removed);
    }

    #endregion

    #region RemoveAsync Tests

    [Fact]
    public async Task RemoveAsync_RemovesTheSecretsOfTheConnectionOnly()
    {
        await SeedAsync(CancellationToken.None);

        await Store.RemoveAsync(ConnectionId, CancellationToken.None);
        await SaveAsync(CancellationToken.None);

        var secretIds = await DbContext.Secrets.Select(entity => entity.SecretId).ToListAsync();
        Assert.Equal(["other-secret"], secretIds);
        Assert.Equal(1, await DbContext.ConnectionSecrets.CountAsync());
        var connectionIds = await DbContext
            .Connections.Select(entity => entity.ConnectionId)
            .ToListAsync();
        Assert.Equal([OtherConnectionId], connectionIds);
    }

    #endregion
}
