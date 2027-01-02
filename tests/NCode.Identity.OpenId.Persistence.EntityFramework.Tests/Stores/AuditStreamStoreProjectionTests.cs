// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Stores;

// Runs on a relational provider, whose executed commands show which tables and columns a projection reads. The signing
// secrets are a collection, so a read runs one query for the streams and one for the metadata of their secrets.
public sealed class AuditStreamStoreProjectionTests : IAsyncLifetime
{
    private const string TenantId = "tenant-1";

    private static DateTimeOffset Now { get; } = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    private SqliteConnection Connection { get; }
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private List<string> ExecutedCommands { get; } = [];
    private AuditStreamStore Store { get; }

    public AuditStreamStoreProjectionTests()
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
        Store = new AuditStreamStore(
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

    private static PersistedAuditStream CreateStream(
        string streamId,
        params PersistedAuditStreamSigningSecret[] signingSecrets
    ) =>
        new()
        {
            TenantId = TenantId,
            StreamId = streamId,
            DisplayName = $"Name of {streamId}",
            Endpoint = $"https://siem.example/{streamId}",
            IsEnabled = true,
            CreatedTime = Now,
            ConcurrencyToken = string.Empty,
            SigningSecrets = signingSecrets,
        };

    private static PersistedAuditStreamSigningSecret CreateSecret(
        string secretId,
        DateTimeOffset? expiryTime = null
    ) =>
        new()
        {
            SecretId = secretId,
            ProtectedValue = $"protected-value-of-{secretId}",
            CreatedTime = Now,
            ExpiryTime = expiryTime,
        };

    // The first stream's secrets are named against the order they are added in, which the read answers.
    private async ValueTask SeedAsync(CancellationToken cancellationToken)
    {
        DbContext.SeedTenant(Provider.GetRequiredService<ISurrogateKeyGenerator>(), TenantId);
        await Store.AddAsync(
            CreateStream(
                "stream-1",
                CreateSecret("secret-b", Now.AddHours(24)),
                CreateSecret("secret-a")
            ),
            cancellationToken
        );
        await Store.AddAsync(CreateStream("stream-2"), cancellationToken);
        await Store.AddAsync(CreateStream("stream-3", CreateSecret("secret-c")), cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);
        await FailDeliveryAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
        ExecutedCommands.Clear();
    }

    private async ValueTask FailDeliveryAsync(CancellationToken cancellationToken)
    {
        var state = await Store.GetStateOrDefaultAsync("stream-1", cancellationToken);
        Assert.NotNull(state);
        state.LastDeliveryTime = Now.AddMinutes(1);
        state.LastFailureTime = Now.AddMinutes(2);
        state.LastError = "http_500";
        state.ConsecutiveFailures = 3;
        state.NextAttemptTime = Now.AddMinutes(3);
        await Store.UpdateStateAsync(state, cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);
    }

    private void AssertReadsNoProtectedValue()
    {
        Assert.Equal(2, ExecutedCommands.Count);
        Assert.Contains(ExecutedCommands, command => command.Contains("SecretId"));
        Assert.All(ExecutedCommands, command => Assert.DoesNotContain("ProtectedValue", command));
        Assert.All(ExecutedCommands, command => Assert.DoesNotContain("SettingsJson", command));
        Assert.Empty(DbContext.ChangeTracker.Entries());
    }

    private static void AssertFirstStream(AuditStreamSummaryProjection projection)
    {
        Assert.Equal(TenantId, projection.TenantId);
        Assert.Equal("stream-1", projection.StreamId);
        Assert.NotEmpty(projection.ConcurrencyToken);
        Assert.Equal("Name of stream-1", projection.DisplayName);
        Assert.Equal("https://siem.example/stream-1", projection.Endpoint);
        Assert.True(projection.IsEnabled);
        Assert.Equal(Now, projection.CreatedTime);

        Assert.Equal(
            ["secret-b", "secret-a"],
            projection.SigningSecrets.Select(secret => secret.SecretId)
        );
        Assert.All(projection.SigningSecrets, secret => Assert.Equal(Now, secret.CreatedTime));
        Assert.Equal(Now.AddHours(24), projection.SigningSecrets[0].ExpiryTime);
        Assert.Null(projection.SigningSecrets[1].ExpiryTime);

        var delivery = Assert.IsType<AuditStreamDeliveryProjection>(projection.Delivery);
        Assert.Equal(Now.AddMinutes(1), delivery.LastDeliveryTime);
        Assert.Equal(Now.AddMinutes(2), delivery.LastFailureTime);
        Assert.Equal("http_500", delivery.LastError);
        Assert.Equal(3, delivery.ConsecutiveFailures);
        Assert.Equal(Now.AddMinutes(3), delivery.NextAttemptTime);
    }

    #endregion

    #region GetOrDefaultAsync Tests

    [Fact]
    public async Task GetOrDefaultAsync_Always_ListsTheSecretsOldestFirst()
    {
        var stream = await Store.GetOrDefaultAsync("stream-1", CancellationToken.None);

        Assert.NotNull(stream);
        Assert.Equal(
            ["secret-b", "secret-a"],
            stream.SigningSecrets.Select(secret => secret.SecretId)
        );
    }

    #endregion

    #region GetSummaryProjectionOrDefaultAsync Tests

    [Fact]
    public async Task GetSummaryProjectionOrDefaultAsync_WhenTheStreamHoldsSecrets_ReturnsTheirMetadataAlone()
    {
        var projection = await Store.GetSummaryProjectionOrDefaultAsync(
            "stream-1",
            CancellationToken.None
        );

        Assert.NotNull(projection);
        AssertReadsNoProtectedValue();
        AssertFirstStream(projection);
    }

    #endregion

    #region GetSummaryProjectionPageAsync Tests

    [Fact]
    public async Task GetSummaryProjectionPageAsync_WhenStreamsHoldSecrets_ReturnsTheirMetadataAlone()
    {
        var page = await Store.GetSummaryProjectionPageAsync(
            new PageRequest { Limit = 2 },
            CancellationToken.None
        );

        AssertReadsNoProtectedValue();
        Assert.NotNull(page.NextCursor);
        Assert.Equal(2, page.Items.Count);
        AssertFirstStream(page.Items[0]);
        Assert.Empty(page.Items[1].SigningSecrets);
    }

    #endregion
}
