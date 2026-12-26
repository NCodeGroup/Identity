// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Passwords;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using NCode.Jose.Json;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Passwords;

public sealed class DefaultPasswordAttemptLimiterTests : BaseTests, IAsyncLifetime
{
    private const string TenantId = "tenant-1";

    private const string ConnectionId = "connection-1";

    private const string UserName = "alice";

    private static DateTimeOffset Now { get; } = new(2026, 10, 23, 12, 0, 0, TimeSpan.Zero);

    private static Keyspace TenantKeyspace { get; } = new(SingleNodeCoordination.Cluster, TenantId);

    private Mock<ICounterService> MockCounterService { get; }

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private FakeLogger<DefaultPasswordAttemptLimiter> Logger { get; } = new();

    private ServiceProvider CoordinationServices { get; }

    private ICounterService SharedCounterService { get; }

    private TenantKeyspaces Keyspaces { get; } = SingleNodeCoordination.CreateTenantKeyspaces();

    private DefaultPasswordAttemptLimiter Limiter { get; }

    public DefaultPasswordAttemptLimiterTests()
    {
        MockCounterService = CreateStrictMock<ICounterService>();
        CoordinationServices = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
        SharedCounterService = CoordinationServices.GetRequiredService<ICounterService>();
        Limiter = new DefaultPasswordAttemptLimiter(MockCounterService.Object, Keyspaces, Logger);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            base.Dispose(disposing);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await CoordinationServices.DisposeAsync();
    }

    private DefaultPasswordAttemptLimiter CreateNode() =>
        new(SharedCounterService, Keyspaces, Logger);

    #region Scaffolding

    private OpenIdContext CreateContext()
    {
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.Setup(x => x.TenantId).Returns(TenantId).Verifiable();

        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.Setup(x => x.Tenant).Returns(mockTenant.Object).Verifiable();

        return mockContext.Object;
    }

    private ResolvedConnection CreateConnection(Mock<IReadOnlySettingCollection> mockSettings) =>
        new()
        {
            Connection = new PersistedConnection
            {
                TenantId = TenantId,
                ConnectionId = ConnectionId,
                Name = "local",
                Strategy = ConnectionStrategyNames.Local,
                DisplayName = "Local",
                IsSystem = false,
                IsEnabled = true,
                Options = JsonElements.EmptyObject,
                Settings = new PersistedConnectionSettings
                {
                    TenantId = TenantId,
                    ConnectionId = ConnectionId,
                    Value = JsonElements.EmptyObject,
                },
            },
            Strategy = CreateLooseMock<IConnectionStrategy>().Object,
            Settings = mockSettings.Object,
        };

    private ResolvedConnection CreateConnectionWithLimit(int limit)
    {
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.PasswordFailedAttemptsLimit))
            .Returns(limit)
            .Verifiable();

        return CreateConnection(mockSettings);
    }

    private ResolvedConnection CreateConnectionWithWindow(TimeSpan window)
    {
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.PasswordFailedAttemptsWindow))
            .Returns(window)
            .Verifiable();

        return CreateConnection(mockSettings);
    }

    #endregion

    #region IsLimitReachedAsync Tests

    [Fact]
    public async Task IsLimitReachedAsync_WhenBelowTheLimit_ReturnsFalse()
    {
        var context = CreateContext();
        var connection = CreateConnectionWithLimit(3);
        var key = DefaultPasswordAttemptLimiter.CreateKey(TenantKeyspace, ConnectionId, UserName);
        MockCounterService
            .Setup(x => x.ReadAsync(key, null, CancellationToken.None))
            .ReturnsAsync(2)
            .Verifiable();

        var result = await Limiter.IsLimitReachedAsync(
            context,
            connection,
            UserName,
            CancellationToken.None
        );

        Assert.False(result);
        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    [Fact]
    public async Task IsLimitReachedAsync_WhenTheLimitIsReached_ReturnsTrueAndLogs()
    {
        var context = CreateContext();
        var connection = CreateConnectionWithLimit(3);
        var key = DefaultPasswordAttemptLimiter.CreateKey(TenantKeyspace, ConnectionId, UserName);
        MockCounterService
            .Setup(x => x.ReadAsync(key, null, CancellationToken.None))
            .ReturnsAsync(3)
            .Verifiable();

        var result = await Limiter.IsLimitReachedAsync(
            context,
            connection,
            UserName,
            CancellationToken.None
        );

        Assert.True(result);
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(EventIds.PasswordAttemptLimitReached, record.Id.Id);
    }

    [Fact]
    public async Task IsLimitReachedAsync_WhenTheCounterStoreFails_Throws()
    {
        var context = CreateContext();
        var connection = CreateConnectionWithLimit(3);
        var key = DefaultPasswordAttemptLimiter.CreateKey(TenantKeyspace, ConnectionId, UserName);
        MockCounterService
            .Setup(x => x.ReadAsync(key, null, CancellationToken.None))
            .ThrowsAsync(new InvalidOperationException("The counter store is down."))
            .Verifiable();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Limiter.IsLimitReachedAsync(context, connection, UserName, CancellationToken.None)
        );

        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    #endregion

    #region RecordFailureAsync Tests

    [Fact]
    public async Task RecordFailureAsync_IncrementsTheCounterUntilTheWindowEnds()
    {
        var window = TimeSpan.FromMinutes(15);
        var context = CreateContext();
        var connection = CreateConnectionWithWindow(window);
        var key = DefaultPasswordAttemptLimiter.CreateKey(TenantKeyspace, ConnectionId, UserName);
        var ttl = new TimeToLive(window);
        MockCounterService
            .Setup(x => x.IncrementAsync(key, 1, ttl, null, CancellationToken.None))
            .ReturnsAsync(1)
            .Verifiable();

        await Limiter.RecordFailureAsync(context, connection, UserName, CancellationToken.None);
    }

    [Fact]
    public async Task RecordFailureAsync_WhenTheCounterStoreFails_Throws()
    {
        var window = TimeSpan.FromMinutes(15);
        var context = CreateContext();
        var connection = CreateConnectionWithWindow(window);
        var key = DefaultPasswordAttemptLimiter.CreateKey(TenantKeyspace, ConnectionId, UserName);
        var ttl = new TimeToLive(window);
        MockCounterService
            .Setup(x => x.IncrementAsync(key, 1, ttl, null, CancellationToken.None))
            .ThrowsAsync(new InvalidOperationException("The counter store is down."))
            .Verifiable();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Limiter.RecordFailureAsync(context, connection, UserName, CancellationToken.None)
        );
    }

    #endregion

    #region ResetAsync Tests

    [Fact]
    public async Task ResetAsync_ResetsTheCounter()
    {
        var key = DefaultPasswordAttemptLimiter.CreateKey(TenantKeyspace, ConnectionId, UserName);
        MockCounterService
            .Setup(x => x.ResetAsync(key, null, CancellationToken.None))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Limiter.ResetAsync(TenantId, ConnectionId, UserName, CancellationToken.None);
    }

    #endregion

    #region Shared Store Tests

    [Fact]
    public async Task RecordFailureAsync_OnOneNode_ReachesTheLimitOnAnother()
    {
        var context = CreateContext();
        var window = TimeSpan.FromMinutes(15);
        var nodeOne = CreateNode();
        var nodeTwo = CreateNode();

        var connectionOne = CreateConnectionWithWindow(window);
        await nodeOne.RecordFailureAsync(context, connectionOne, UserName, CancellationToken.None);
        var connectionTwo = CreateConnectionWithWindow(window);
        await nodeTwo.RecordFailureAsync(context, connectionTwo, "ALICE", CancellationToken.None);

        var limitConnection = CreateConnectionWithLimit(2);
        var result = await nodeOne.IsLimitReachedAsync(
            context,
            limitConnection,
            UserName,
            CancellationToken.None
        );

        Assert.True(result);
    }

    [Fact]
    public async Task ResetAsync_OnOneNode_ClearsTheCountOnAnother()
    {
        var context = CreateContext();
        var window = TimeSpan.FromMinutes(15);
        var nodeOne = CreateNode();
        var nodeTwo = CreateNode();

        var connection = CreateConnectionWithWindow(window);
        await nodeOne.RecordFailureAsync(context, connection, UserName, CancellationToken.None);
        await nodeTwo.ResetAsync(TenantId, ConnectionId, UserName, CancellationToken.None);

        var limitConnection = CreateConnectionWithLimit(1);
        var result = await nodeOne.IsLimitReachedAsync(
            context,
            limitConnection,
            UserName,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task RecordFailureAsync_WhenTheWindowEnds_TheCountExpires()
    {
        var context = CreateContext();
        var window = TimeSpan.FromMinutes(15);
        var node = CreateNode();

        var connection = CreateConnectionWithWindow(window);
        await node.RecordFailureAsync(context, connection, UserName, CancellationToken.None);
        var interval = TimeSpan.FromSeconds(1);
        TimeProvider.Advance(window + interval);

        var limitConnection = CreateConnectionWithLimit(1);
        var result = await node.IsLimitReachedAsync(
            context,
            limitConnection,
            UserName,
            CancellationToken.None
        );

        Assert.False(result);
    }

    #endregion

    #region CreateKey Tests

    [Theory]
    [InlineData("alice", "ALICE")]
    [InlineData("\u212Aate", "kate")]
    [InlineData("\u017Fam", "sam")]
    [InlineData("jose\u0301", "jos\u00E9")]
    public void CreateKey_FoldsEverySpellingOfOneName(string first, string second)
    {
        var firstKey = DefaultPasswordAttemptLimiter.CreateKey(TenantKeyspace, ConnectionId, first);
        var secondKey = DefaultPasswordAttemptLimiter.CreateKey(
            TenantKeyspace,
            ConnectionId,
            second
        );

        Assert.Equal(firstKey, secondKey);
    }

    [Fact]
    public void CreateKey_SeparatesTenants()
    {
        var keyspaceA = Keyspaces.ForTenant("a");
        var firstKey = DefaultPasswordAttemptLimiter.CreateKey(keyspaceA, ConnectionId, UserName);
        var keyspaceB = Keyspaces.ForTenant("b");
        var secondKey = DefaultPasswordAttemptLimiter.CreateKey(keyspaceB, ConnectionId, UserName);

        Assert.NotEqual(firstKey, secondKey);
    }

    [Fact]
    public void CreateKey_SeparatesConnections()
    {
        var firstKey = DefaultPasswordAttemptLimiter.CreateKey(
            TenantKeyspace,
            "connection-a",
            UserName
        );
        var secondKey = DefaultPasswordAttemptLimiter.CreateKey(
            TenantKeyspace,
            "connection-b",
            UserName
        );

        Assert.NotEqual(firstKey, secondKey);
    }

    [Fact]
    public void CreateKey_SeparatesConnectionIdsThatDifferOnlyByCase()
    {
        var firstKey = DefaultPasswordAttemptLimiter.CreateKey(
            TenantKeyspace,
            "Connection-a",
            UserName
        );
        var secondKey = DefaultPasswordAttemptLimiter.CreateKey(
            TenantKeyspace,
            "connection-a",
            UserName
        );

        Assert.NotEqual(firstKey, secondKey);
    }

    #endregion
}
