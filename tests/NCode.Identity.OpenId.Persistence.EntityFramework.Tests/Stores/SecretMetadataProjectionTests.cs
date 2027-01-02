// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Secrets;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Stores;

// Runs on a relational provider, whose executed commands show which columns a projection returns. Every owner of
// secrets answers the same metadata, so each test runs for each of them.
public sealed class SecretMetadataProjectionTests : IAsyncLifetime
{
    private const string TenantId = "tenant-1";
    private const string OtherTenantId = "tenant-2";

    private static DateTimeOffset Now { get; } = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    private SqliteConnection Connection { get; }
    private ServiceProvider Provider { get; }
    private TestAmbientTenantAccessor AmbientTenantAccessor { get; } = new();
    private OpenIdDbContext DbContext { get; }
    private List<string> ExecutedCommands { get; } = [];
    private TenantStore TenantStore { get; }
    private ClientStore ClientStore { get; }
    private ResourceServerStore ResourceServerStore { get; }
    private ConnectionStore ConnectionStore { get; }

    public SecretMetadataProjectionTests()
    {
        Connection = new SqliteConnection("DataSource=:memory:");
        Connection.Open();

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<IAmbientTenantAccessor>(AmbientTenantAccessor);
        serviceCollection.AddTestOpenIdDbContext(options =>
            options
                .UseSqlite(Connection)
                .LogTo(ExecutedCommands.Add, [RelationalEventId.CommandExecuted])
        );
        Provider = serviceCollection.BuildServiceProvider();

        DbContext = Provider.GetRequiredService<OpenIdDbContext>();
        DbContext.Database.EnsureCreated();

        // The stores ask the provider for no other store here, so the strict mock has nothing to set up.
        var storeProvider = new Mock<IStoreProvider>(MockBehavior.Strict).Object;
        var keyGenerator = Provider.GetRequiredService<ISurrogateKeyGenerator>();
        var cursorProtector = TestPageCursorProtector.Instance;
        TenantStore = new TenantStore(storeProvider, keyGenerator, cursorProtector, DbContext);
        ClientStore = new ClientStore(
            storeProvider,
            keyGenerator,
            cursorProtector,
            DbContext,
            TestCryptoServices.CreateResourceIdGenerator()
        );
        ResourceServerStore = new ResourceServerStore(
            storeProvider,
            keyGenerator,
            cursorProtector,
            DbContext
        );
        ConnectionStore = new ConnectionStore(
            storeProvider,
            keyGenerator,
            cursorProtector,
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

    public static TheoryData<string> Owners { get; } =
        new("tenant", "client", "resource-server", "connection");

    // An owner's secrets are named against the order they are added in, which the read answers.
    private static PersistedSecret[] CreateSecrets(string owner) =>
        [
            new PersistedSecretBuilder
            {
                SecretId = $"{owner}-z-key",
                KeyId = "kid-1",
                Use = SecretKeyUses.Signature,
                Algorithm = "PS256",
                CreatedWhen = Now,
                ActivatesWhen = Now.AddDays(1),
                RetiresWhen = Now.AddDays(2),
                ExpiresWhen = Now.AddDays(3),
                SecretType = SecretTypes.Rsa,
                SecretEncoding = SecretEncodings.Pkcs8,
                ManagedBy = "rollover",
                KeySizeBits = 2048,
                EncodedValue = "envelope",
                PublicKey = "public-half",
            }.Build(),
            new PersistedSecretBuilder
            {
                SecretId = $"{owner}-y-remote",
                SecretEncoding = SecretEncodings.Remote,
                EncodedValue = "aws-kms:arn:aws:kms:us-west-2:111122223333:key/k",
            }.Build(),
            new PersistedSecretBuilder
            {
                SecretId = $"{owner}-x-malformed",
                SecretEncoding = SecretEncodings.Remote,
                EncodedValue = "no-separator",
            }.Build(),
            new PersistedSecretBuilder
            {
                SecretId = $"{owner}-w-local",
                EncodedValue = "aws-kms:not-a-reference",
            }.Build(),
        ];

    private async ValueTask SeedAsync(CancellationToken cancellationToken)
    {
        DbContext.SeedTeam(Provider.GetRequiredService<ISurrogateKeyGenerator>(), "platform");
        await TenantStore.AddAsync(
            new PersistedTenantBuilder
            {
                TenantId = TenantId,
                Secrets = CreateSecrets("tenant"),
            }.Build(),
            cancellationToken
        );
        await TenantStore.AddAsync(
            new PersistedTenantBuilder { TenantId = OtherTenantId }.Build(),
            cancellationToken
        );
        await DbContext.SaveChangesAsync(cancellationToken);

        await ClientStore.AddAsync(
            new PersistedClientBuilder
            {
                TenantId = TenantId,
                ClientId = "client-1",
                Secrets = CreateSecrets("client"),
            }.Build(),
            cancellationToken
        );
        await ResourceServerStore.AddAsync(
            new PersistedResourceServerBuilder
            {
                TenantId = TenantId,
                ResourceServerId = "resource-server-1",
                Secrets = CreateSecrets("resource-server"),
            }.Build(),
            cancellationToken
        );
        await ConnectionStore.AddAsync(
            new PersistedConnectionBuilder
            {
                TenantId = TenantId,
                ConnectionId = "connection-1",
                Secrets = CreateSecrets("connection"),
            }.Build(),
            cancellationToken
        );
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
        ExecutedCommands.Clear();
        AmbientTenantAccessor.TenantId = TenantId;
    }

    private async ValueTask<SecretsAnswer?> GetSecretsAsync(
        string owner,
        string ownerId,
        CancellationToken cancellationToken
    )
    {
        switch (owner)
        {
            case "tenant":
                var tenant = await TenantStore.GetSecretsProjectionOrDefaultAsync(
                    ownerId,
                    cancellationToken
                );
                return tenant is null
                    ? null
                    : new SecretsAnswer(
                        tenant.TenantId,
                        tenant.TenantId,
                        tenant.ConcurrencyToken,
                        tenant.Secrets
                    );

            case "client":
                var client = await ClientStore.GetSecretsProjectionOrDefaultAsync(
                    ownerId,
                    cancellationToken
                );
                return client is null
                    ? null
                    : new SecretsAnswer(
                        client.TenantId,
                        client.ClientId,
                        client.ConcurrencyToken,
                        client.Secrets
                    );

            case "resource-server":
                var resourceServer = await ResourceServerStore.GetSecretsProjectionOrDefaultAsync(
                    ownerId,
                    cancellationToken
                );
                return resourceServer is null
                    ? null
                    : new SecretsAnswer(
                        resourceServer.TenantId,
                        resourceServer.ResourceServerId,
                        resourceServer.ConcurrencyToken,
                        resourceServer.Secrets
                    );

            default:
                var connection = await ConnectionStore.GetSecretsProjectionOrDefaultAsync(
                    ownerId,
                    cancellationToken
                );
                return connection is null
                    ? null
                    : new SecretsAnswer(
                        connection.TenantId,
                        connection.ConnectionId,
                        connection.ConcurrencyToken,
                        connection.Secrets
                    );
        }
    }

    private ValueTask<SecretMetadataProjection?> GetSecretAsync(
        string owner,
        string secretId,
        CancellationToken cancellationToken
    ) =>
        owner switch
        {
            "tenant" => TenantStore.GetSecretProjectionOrDefaultAsync(
                TenantId,
                secretId,
                cancellationToken
            ),
            "client" => ClientStore.GetSecretProjectionOrDefaultAsync(
                "client-1",
                secretId,
                cancellationToken
            ),
            "resource-server" => ResourceServerStore.GetSecretProjectionOrDefaultAsync(
                "resource-server-1",
                secretId,
                cancellationToken
            ),
            _ => ConnectionStore.GetSecretProjectionOrDefaultAsync(
                "connection-1",
                secretId,
                cancellationToken
            ),
        };

    private async ValueTask<string> GetSecretsTokenAsync(
        string owner,
        CancellationToken cancellationToken
    ) =>
        owner switch
        {
            "tenant" => await DbContext
                .Tenants.Where(entity => entity.TenantId == TenantId)
                .Select(entity => entity.SecretsConcurrencyToken)
                .SingleAsync(cancellationToken),
            "client" => await DbContext
                .Clients.Select(entity => entity.SecretsConcurrencyToken)
                .SingleAsync(cancellationToken),
            "resource-server" => await DbContext
                .ResourceServers.Select(entity => entity.SecretsConcurrencyToken)
                .SingleAsync(cancellationToken),
            _ => await DbContext
                .Connections.Select(entity => entity.SecretsConcurrencyToken)
                .SingleAsync(cancellationToken),
        };

    // The stored value stands in a command only inside a function's argument, which reads the provider's name from it.
    private void AssertReturnsNoValue()
    {
        Assert.NotEmpty(ExecutedCommands);
        Assert.All(
            ExecutedCommands,
            command => Assert.DoesNotMatch("""(?<!\()"\w+"\."EncodedValue\b""", command)
        );
        Assert.All(ExecutedCommands, command => Assert.DoesNotContain("PublicKey", command));
        Assert.All(ExecutedCommands, command => Assert.DoesNotContain("SettingsJson", command));
        Assert.Empty(DbContext.ChangeTracker.Entries());
    }

    private static void AssertKey(string owner, SecretMetadataProjection secret)
    {
        Assert.Equal($"{owner}-z-key", secret.SecretId);
        Assert.Equal("kid-1", secret.KeyId);
        Assert.NotEmpty(secret.ConcurrencyToken);
        Assert.Equal(SecretKeyUses.Signature, secret.Use);
        Assert.Equal("PS256", secret.Algorithm);
        Assert.Equal(Now, secret.CreatedWhen);
        Assert.Equal(Now.AddDays(1), secret.ActivatesWhen);
        Assert.Equal(Now.AddDays(2), secret.RetiresWhen);
        Assert.Equal(Now.AddDays(3), secret.ExpiresWhen);
        Assert.Equal(SecretTypes.Rsa, secret.SecretType);
        Assert.Equal(SecretEncodings.Pkcs8, secret.SecretEncoding);
        Assert.Equal("rollover", secret.ManagedBy);
        Assert.Equal(2048, secret.KeySizeBits);
        Assert.Null(secret.RemoteKeyProvider);
    }

    private sealed record SecretsAnswer(
        string TenantId,
        string OwnerId,
        string ConcurrencyToken,
        IReadOnlyList<SecretMetadataProjection> Secrets
    );

    // Seeds unscoped, and then reads within the tenant that a test names.
    private sealed class TestAmbientTenantAccessor : IAmbientTenantAccessor
    {
        public string? TenantId { get; set; }

        public bool IsScoped => TenantId is not null;

        public bool IsUnscoped => TenantId is null;

        public string? UnscopedReason => IsUnscoped ? "test" : null;

        public IDisposable BeginScope(string tenantId) => throw new NotSupportedException();

        public IDisposable BeginUnscoped(string reason) => throw new NotSupportedException();
    }

    #endregion

    #region SecretProjections Tests

    // The server runs on Postgres, whose provider can't translate every call that SQLite's can. Nothing connects here:
    // the query is only translated.
    [Fact]
    public async Task Metadata_OnPostgres_ReadsTheProviderInTheDatabase()
    {
        var options = new DbContextOptionsBuilder<OpenIdDbContext>()
            .UseNpgsql("Host=localhost")
            .UseApplicationServiceProvider(Provider)
            .Options;
        await using var dbContext = new OpenIdDbContext(
            options,
            AmbientTenantAccessor,
            [new CoreModelContributor()],
            []
        );

        var command = dbContext.Secrets.Select(SecretProjections.Metadata).ToQueryString();

        Assert.Contains("""strpos(s."EncodedValue", ':')""", command);
        Assert.DoesNotMatch("""(?<!\()s\."EncodedValue\b""", command);
        Assert.DoesNotContain("PublicKey", command);
    }

    #endregion

    #region GetSecretsProjectionOrDefaultAsync Tests

    [Theory]
    [MemberData(nameof(Owners))]
    public async Task GetSecretsProjectionOrDefaultAsync_WhenTheOwnerHoldsSecrets_ReturnsTheirMetadataOldestFirst(
        string owner
    )
    {
        // An identifier is compared without regard to case, and the answer holds it as it is stored.
        var answer = await GetSecretsAsync(
            owner,
            $"{owner}-1".ToUpperInvariant(),
            CancellationToken.None
        );

        Assert.NotNull(answer);
        AssertReturnsNoValue();
        Assert.Equal(TenantId, answer.TenantId);
        Assert.Equal($"{owner}-1", answer.OwnerId);
        Assert.Equal(
            await GetSecretsTokenAsync(owner, CancellationToken.None),
            answer.ConcurrencyToken
        );
        Assert.Equal(
            [$"{owner}-z-key", $"{owner}-y-remote", $"{owner}-x-malformed", $"{owner}-w-local"],
            answer.Secrets.Select(secret => secret.SecretId)
        );
        AssertKey(owner, answer.Secrets[0]);
        Assert.Equal(
            [null, "aws-kms", null, null],
            answer.Secrets.Select(secret => secret.RemoteKeyProvider)
        );
    }

    [Theory]
    [MemberData(nameof(Owners))]
    public async Task GetSecretsProjectionOrDefaultAsync_WhenTheOwnerIsMissing_ReturnsNull(
        string owner
    )
    {
        var answer = await GetSecretsAsync(owner, "missing", CancellationToken.None);

        Assert.Null(answer);
    }

    [Theory]
    [InlineData("client")]
    [InlineData("resource-server")]
    [InlineData("connection")]
    public async Task GetSecretsProjectionOrDefaultAsync_WhenAnotherTenantHoldsTheOwner_ReturnsNull(
        string owner
    )
    {
        AmbientTenantAccessor.TenantId = OtherTenantId;

        var answer = await GetSecretsAsync(owner, $"{owner}-1", CancellationToken.None);

        Assert.Null(answer);
    }

    // The tenant's own row is read in any scope, since no tenant owns it, and its secrets only in the tenant's.
    [Fact]
    public async Task GetSecretsProjectionOrDefaultAsync_ForATenantOutsideTheScope_ReturnsItWithoutSecrets()
    {
        AmbientTenantAccessor.TenantId = OtherTenantId;

        var answer = await GetSecretsAsync("tenant", TenantId, CancellationToken.None);

        Assert.NotNull(answer);
        Assert.Equal(TenantId, answer.TenantId);
        Assert.Empty(answer.Secrets);
    }

    #endregion

    #region GetSecretProjectionOrDefaultAsync Tests

    [Theory]
    [MemberData(nameof(Owners))]
    public async Task GetSecretProjectionOrDefaultAsync_WhenTheOwnerHoldsTheSecret_ReturnsItsMetadata(
        string owner
    )
    {
        var key = await GetSecretAsync(owner, $"{owner}-Z-KEY", CancellationToken.None);
        var remote = await GetSecretAsync(owner, $"{owner}-y-remote", CancellationToken.None);

        AssertReturnsNoValue();
        Assert.NotNull(key);
        AssertKey(owner, key);
        Assert.Equal("aws-kms", remote?.RemoteKeyProvider);
    }

    [Theory]
    [MemberData(nameof(Owners))]
    public async Task GetSecretProjectionOrDefaultAsync_WhenAnotherOwnerHoldsTheSecret_ReturnsNull(
        string owner
    )
    {
        var other = string.Equals(owner, "client", StringComparison.Ordinal) ? "tenant" : "client";

        var secret = await GetSecretAsync(owner, $"{other}-z-key", CancellationToken.None);

        Assert.Null(secret);
    }

    [Theory]
    [MemberData(nameof(Owners))]
    public async Task GetSecretProjectionOrDefaultAsync_WhenScopedToAnotherTenant_ReturnsNull(
        string owner
    )
    {
        AmbientTenantAccessor.TenantId = OtherTenantId;

        var secret = await GetSecretAsync(owner, $"{owner}-z-key", CancellationToken.None);

        Assert.Null(secret);
    }

    #endregion
}
