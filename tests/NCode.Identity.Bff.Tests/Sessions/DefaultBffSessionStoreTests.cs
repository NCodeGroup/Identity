// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.Bff.Tests.Coordination;
using Xunit;

namespace NCode.Identity.Bff.Tests.Sessions;

public class DefaultBffSessionStoreTests : BaseTests, IAsyncLifetime
{
    private const string Issuer = "https://op.example";

    private static DateTimeOffset Now { get; } = new(2026, 1, 2, 3, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset Idle { get; } = new(2026, 1, 2, 4, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset Absolute { get; } = new(2026, 1, 2, 11, 0, 0, TimeSpan.Zero);
    private static BffSessionClient Client { get; } = new("default", Issuer, "client-1");
    private static TimeSpan FiveMinutesDuration { get; } = TimeSpan.FromMinutes(5);
    private static TimeToLive FiveMinutes { get; } = new(FiveMinutesDuration);

    private FakeTimeProvider Time { get; } = new(Now);
    private ServiceProvider Provider { get; }
    private DefaultBffSessionStore Store { get; }

    // The sessions, transactions, indexes and leases are in the in-process provider.
    public DefaultBffSessionStoreTests()
    {
        Provider = BffCoordination.CreateServiceProvider(Time);
        Store = CreateStore();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await Provider.DisposeAsync();

    private DefaultBffSessionStore CreateStore()
    {
        var records = Provider.GetRequiredService<IRecordService>();
        var transactions = Provider.GetRequiredService<ITransactionService>();
        var hostOptions = BffCoordination.CreateHostOptions();
        return new DefaultBffSessionStore(records, transactions, hostOptions, Time);
    }

    private static BffSessionRecord CreateRecord(
        string storeKey = "store-key",
        string? sessionId = "sid-1",
        BffSessionClient? client = null,
        long version = 1
    )
    {
        var sessionClient = client ?? Client;
        var metadata = new BffSessionMetadata
        {
            Frontend = sessionClient.Frontend,
            Authority = sessionClient.Authority,
            ClientId = sessionClient.ClientId,
            Issuer = Issuer,
            Subject = "sub-1",
            SessionId = sessionId,
            CreatedAt = Now,
            LastAccessedAt = Now,
            AbsoluteExpiresAt = Absolute,
            IdleExpiresAt = Idle,
        };
        return new BffSessionRecord(storeKey, version, metadata, new byte[] { 1, 2, 3 });
    }

    private static async ValueTask<bool> CreateAsync(
        DefaultBffSessionStore store,
        string storeKey,
        BffSessionClient? client,
        CancellationToken cancellationToken
    )
    {
        var record = CreateRecord(storeKey, client: client);
        return await store.TryCreateAsync(record, cancellationToken);
    }

    private static async ValueTask<bool> ReplaceAsync(
        DefaultBffSessionStore store,
        long expectedVersion,
        CancellationToken cancellationToken
    )
    {
        var record = CreateRecord(version: expectedVersion + 1);
        return await store.TryReplaceAsync(record, expectedVersion, cancellationToken);
    }

    private static List<string> Sorted(IReadOnlyList<string> storeKeys) =>
        [.. storeKeys.Order(StringComparer.Ordinal)];

    private DefaultBffSessionStore CreateFailingStore(Exception exception)
    {
        var records = CreateStrictMock<IRecordService>();
        records
            .Setup(x =>
                x.ReadAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(exception)
            .Verifiable(Times.Once);
        var transactions = Provider.GetRequiredService<ITransactionService>();
        var hostOptions = BffCoordination.CreateHostOptions();
        return new DefaultBffSessionStore(records.Object, transactions, hostOptions, Time);
    }

    private DefaultBffSessionStore CreateStoreOver(IRecordService records)
    {
        var transactions = Provider.GetRequiredService<ITransactionService>();
        var hostOptions = BffCoordination.CreateHostOptions();
        return new DefaultBffSessionStore(records, transactions, hostOptions, Time);
    }

    private (
        DefaultBffSessionStore Store,
        List<RecordTransaction> Transactions
    ) CreateRecordingStore()
    {
        var inner = Provider.GetRequiredService<ITransactionService>();
        var executed = new List<RecordTransaction>();
        var transactions = CreateStrictMock<ITransactionService>();
        transactions
            .Setup(x =>
                x.ExecuteAsync(
                    It.IsAny<RecordTransaction>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    RecordTransaction transaction,
                    OperationOptions? options,
                    CancellationToken token
                ) =>
                {
                    executed.Add(transaction);
                    return inner.ExecuteAsync(transaction, options, token);
                }
            )
            .Verifiable();
        var records = Provider.GetRequiredService<IRecordService>();
        var hostOptions = BffCoordination.CreateHostOptions();
        var store = new DefaultBffSessionStore(records, transactions.Object, hostOptions, Time);
        return (store, executed);
    }

    private Mock<IRecordService> CreateRecordsOverProvider()
    {
        var inner = Provider.GetRequiredService<IRecordService>();
        var records = new Mock<IRecordService>();
        records
            .Setup(x =>
                x.ReadAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (CoordinationKey key, OperationOptions? options, CancellationToken token) =>
                    inner.ReadAsync(key, options, token)
            );
        records
            .Setup(x =>
                x.CompareAndSwapAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<Revision>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    CoordinationKey key,
                    Revision revision,
                    ReadOnlyMemory<byte> value,
                    RecordLifetime lifetime,
                    OperationOptions? options,
                    CancellationToken token
                ) => inner.CompareAndSwapAsync(key, revision, value, lifetime, options, token)
            );
        return records;
    }

    #region TryReplaceAsync Tests

    [Fact]
    public async Task TryReplaceAsync_WrittenByAnotherNodeAfterTheRead_IsRefused()
    {
        await CreateAsync(Store, "store-key", null, CancellationToken.None);
        var inner = Provider.GetRequiredService<IRecordService>();
        var records = CreateRecordsOverProvider();
        var otherNode = CreateStore();
        records
            .Setup(x =>
                x.ReadAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                async (CoordinationKey key, OperationOptions? options, CancellationToken token) =>
                {
                    var read = await inner.ReadAsync(key, options, token);
                    await ReplaceAsync(otherNode, 1, token);
                    return read;
                }
            );
        var store = CreateStoreOver(records.Object);

        var replaced = await ReplaceAsync(store, 1, CancellationToken.None);

        var result = await Store.GetAsync("store-key", CancellationToken.None);
        Assert.False(replaced);
        Assert.NotNull(result);
        Assert.Equal(2, result.Version);
    }

    [Fact]
    public async Task TryReplaceAsync_AlreadyExpired_ReturnsFalse()
    {
        await CreateAsync(Store, "store-key", null, CancellationToken.None);
        Time.SetUtcNow(Idle);

        var replaced = await ReplaceAsync(Store, 1, CancellationToken.None);

        Assert.False(replaced);
    }

    #endregion

    #region Session Tests

    [Fact]
    public async Task TryReplaceAsync_StaleVersion_IsRefused()
    {
        var otherNode = CreateStore();
        await CreateAsync(Store, "store-key", null, CancellationToken.None);
        var first = await ReplaceAsync(Store, 1, CancellationToken.None);

        var stale = await ReplaceAsync(otherNode, 1, CancellationToken.None);

        Assert.True(first);
        Assert.False(stale);
    }

    [Fact]
    public async Task TryCreateAsync_Created_IndexesTheSessionByItsSessionIdSubjectAndClient()
    {
        var created = await CreateAsync(Store, "store-key", null, CancellationToken.None);

        var bySessionId = await Store.FindBySessionIdAsync(Issuer, "sid-1", CancellationToken.None);
        var bySubject = await Store.FindBySubjectAsync(Issuer, "sub-1", CancellationToken.None);
        var byClient = await Store.FindByClientAsync(Client, CancellationToken.None);

        Assert.True(created);
        Assert.Equal(["store-key"], bySessionId);
        Assert.Equal(["store-key"], bySubject);
        Assert.Equal(["store-key"], byClient);
    }

    [Fact]
    public async Task TryCreateAsync_Created_WritesTheRecordAndEveryEntryInOneTransaction()
    {
        var (store, executed) = CreateRecordingStore();

        var created = await CreateAsync(store, "store-key", null, CancellationToken.None);

        Assert.True(created);
        var transaction = Assert.Single(executed);
        var condition = Assert.Single(transaction.Conditions);
        Assert.Equal(RecordConditionKind.Absent, condition.Kind);
        Assert.Equal(5, transaction.OnSuccess.Length);
        Assert.All(transaction.OnSuccess, write => Assert.Equal(RecordWriteKind.Put, write.Kind));
        Assert.Contains(transaction.OnSuccess, write => write.Key.Equals(condition.Key));
    }

    [Fact]
    public async Task TryCreateAsync_KeyExists_WritesNoEntryOfTheSecondSession()
    {
        await CreateAsync(Store, "store-key", null, CancellationToken.None);
        var other = new BffSessionClient("default", Issuer, "client-2");

        var second = await CreateAsync(Store, "store-key", other, CancellationToken.None);

        var byClient = await Store.FindByClientAsync(other, CancellationToken.None);
        var clients = await Store.FindClientsAsync([], CancellationToken.None);
        Assert.False(second);
        Assert.Empty(byClient);
        Assert.Equal([Client], clients);
    }

    [Fact]
    public async Task TryCreateAsync_NoSessionId_IndexesTheSubjectOnly()
    {
        var record = CreateRecord(sessionId: null);

        var created = await Store.TryCreateAsync(record, CancellationToken.None);

        var bySubject = await Store.FindBySubjectAsync(Issuer, "sub-1", CancellationToken.None);
        Assert.True(created);
        Assert.Equal(["store-key"], bySubject);
    }

    [Fact]
    public async Task TryCreateAsync_KeyExists_ReturnsFalse()
    {
        await CreateAsync(Store, "store-key", null, CancellationToken.None);

        var second = await CreateAsync(Store, "store-key", null, CancellationToken.None);

        Assert.False(second);
    }

    [Fact]
    public async Task TryCreateAsync_AlreadyExpired_ReturnsFalse()
    {
        Time.SetUtcNow(Idle);

        var created = await CreateAsync(Store, "store-key", null, CancellationToken.None);

        Assert.False(created);
    }

    [Fact]
    public async Task GetAsync_Present_ReturnsTheRecordWithItsVersion()
    {
        var record = CreateRecord(version: 7);
        await Store.TryCreateAsync(record, CancellationToken.None);

        var result = await Store.GetAsync("store-key", CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(7, result.Version);
        Assert.Equal("sid-1", result.Metadata.SessionId);
        Assert.Equal(Absolute, result.Metadata.AbsoluteExpiresAt);
        var payload = result.ProtectedPayload.ToArray();
        Assert.Equal(new byte[] { 1, 2, 3 }, payload);
    }

    [Fact]
    public async Task GetAsync_AfterTheIdleExpiry_ReturnsNull()
    {
        await CreateAsync(Store, "store-key", null, CancellationToken.None);
        Time.SetUtcNow(Idle);

        var result = await Store.GetAsync("store-key", CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetAsync_Malformed_ReturnsNull()
    {
        var records = Provider.GetRequiredService<IRecordService>();
        var segment = BffStoreKeys.Session("store-key");
        var key = BffCoordination.Keyspace.CreateKey(segment);
        var lifetime = RecordLifetime.ForTimeToLive(FiveMinutes);
        await records.CreateAsync(
            key,
            new byte[] { 1, 2 },
            lifetime,
            options: null,
            CancellationToken.None
        );

        var result = await Store.GetAsync("store-key", CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task TryReplaceAsync_ExpectedVersion_ReplacesTheRecord()
    {
        await CreateAsync(Store, "store-key", null, CancellationToken.None);

        var replaced = await ReplaceAsync(Store, 1, CancellationToken.None);

        var result = await Store.GetAsync("store-key", CancellationToken.None);
        Assert.True(replaced);
        Assert.NotNull(result);
        Assert.Equal(2, result.Version);
    }

    [Fact]
    public async Task TryReplaceAsync_Absent_ReturnsFalse()
    {
        var replaced = await ReplaceAsync(Store, 1, CancellationToken.None);

        Assert.False(replaced);
    }

    [Fact]
    public async Task RemoveAsync_Present_RemovesTheRecordAndItsEntries()
    {
        await CreateAsync(Store, "store-key", null, CancellationToken.None);
        var record = CreateRecord();

        var removed = await Store.RemoveAsync("store-key", record.Metadata, CancellationToken.None);

        var result = await Store.GetAsync("store-key", CancellationToken.None);
        var bySessionId = await Store.FindBySessionIdAsync(Issuer, "sid-1", CancellationToken.None);
        var bySubject = await Store.FindBySubjectAsync(Issuer, "sub-1", CancellationToken.None);
        var byClient = await Store.FindByClientAsync(Client, CancellationToken.None);
        Assert.True(removed);
        Assert.Null(result);
        Assert.Empty(bySessionId);
        Assert.Empty(bySubject);
        Assert.Empty(byClient);
    }

    [Fact]
    public async Task RemoveAsync_CalledConcurrentlyForOneSession_ReportsRemovedToExactlyOneCaller()
    {
        await CreateAsync(Store, "store-key", null, CancellationToken.None);
        var record = CreateRecord();

        var first = Store
            .RemoveAsync("store-key", record.Metadata, CancellationToken.None)
            .AsTask();
        var second = Store
            .RemoveAsync("store-key", record.Metadata, CancellationToken.None)
            .AsTask();
        var results = await Task.WhenAll(first, second);

        var removedCount = results.Count(removed => removed);
        var result = await Store.GetAsync("store-key", CancellationToken.None);
        var bySessionId = await Store.FindBySessionIdAsync(Issuer, "sid-1", CancellationToken.None);
        var bySubject = await Store.FindBySubjectAsync(Issuer, "sub-1", CancellationToken.None);
        var byClient = await Store.FindByClientAsync(Client, CancellationToken.None);
        Assert.Equal(1, removedCount);
        Assert.Null(result);
        Assert.Empty(bySessionId);
        Assert.Empty(bySubject);
        Assert.Empty(byClient);
    }

    [Fact]
    public async Task RemoveAsync_Present_RemovesTheRecordAndEveryEntryInOneTransaction()
    {
        await CreateAsync(Store, "store-key", null, CancellationToken.None);
        var (store, executed) = CreateRecordingStore();
        var record = CreateRecord();

        var removed = await store.RemoveAsync("store-key", record.Metadata, CancellationToken.None);

        Assert.True(removed);
        var transaction = Assert.Single(executed);
        var condition = Assert.Single(transaction.Conditions);
        Assert.Equal(RecordConditionKind.Absent, condition.Kind);
        Assert.Equal(3, transaction.OnSuccess.Length);
        Assert.Equal(4, transaction.OnFailure.Length);
        Assert.All(
            transaction.OnFailure,
            write => Assert.Equal(RecordWriteKind.Delete, write.Kind)
        );
        Assert.Contains(transaction.OnFailure, write => write.Key.Equals(condition.Key));
    }

    [Fact]
    public async Task RemoveAsync_AlreadyGone_ReturnsFalse()
    {
        var record = CreateRecord();

        var removed = await Store.RemoveAsync("store-key", record.Metadata, CancellationToken.None);

        Assert.False(removed);
    }

    [Fact]
    public async Task GetAsync_ProviderFails_ThrowsStoreUnavailable()
    {
        var exception = new CoordinationException("unavailable", false, "The provider is down.");
        var store = CreateFailingStore(exception);

        var thrown = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await store.GetAsync("store-key", CancellationToken.None)
        );

        Assert.Same(exception, thrown.InnerException);
    }

    [Fact]
    public async Task GetAsync_Canceled_PropagatesTheCancellation()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        var canceled = new OperationCanceledException(source.Token);
        var store = CreateFailingStore(canceled);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await store.GetAsync("store-key", source.Token)
        );
    }

    #endregion

    #region Lookup Tests

    [Fact]
    public async Task FindBySessionIdAsync_SessionsOfTwoNodes_ReturnsEverySession()
    {
        var otherNode = CreateStore();
        await CreateAsync(Store, "store-key-1", null, CancellationToken.None);
        await CreateAsync(otherNode, "store-key-2", null, CancellationToken.None);

        var bySessionId = await Store.FindBySessionIdAsync(Issuer, "sid-1", CancellationToken.None);

        var sessionIdKeys = Sorted(bySessionId);
        Assert.Equal(["store-key-1", "store-key-2"], sessionIdKeys);
    }

    [Fact]
    public async Task FindBySubjectAsync_SessionsOfTwoNodes_ReturnsEverySession()
    {
        var otherNode = CreateStore();
        await CreateAsync(Store, "store-key-1", null, CancellationToken.None);
        await CreateAsync(otherNode, "store-key-2", null, CancellationToken.None);

        var bySubject = await otherNode.FindBySubjectAsync(Issuer, "sub-1", CancellationToken.None);

        var subjectKeys = Sorted(bySubject);
        Assert.Equal(["store-key-1", "store-key-2"], subjectKeys);
    }

    [Fact]
    public async Task FindBySubjectAsync_MoreSessionsThanASetHolds_ReturnsEverySession()
    {
        const int count = CoordinationLimits.MaxSetMembers + 1;
        var expected = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var storeKey = $"store-key-{i:D5}";
            expected.Add(storeKey);
            await CreateAsync(Store, storeKey, null, CancellationToken.None);
        }

        var bySubject = await Store.FindBySubjectAsync(Issuer, "sub-1", CancellationToken.None);
        var byClient = await Store.FindByClientAsync(Client, CancellationToken.None);

        var subjectKeys = Sorted(bySubject);
        var clientKeys = Sorted(byClient);
        Assert.Equal(expected, subjectKeys);
        Assert.Equal(expected, clientKeys);
    }

    [Fact]
    public async Task FindByClientAsync_ManySessions_ReturnsEverySession()
    {
        var expected = new List<string>();
        for (var i = 0; i < 100; i++)
        {
            var storeKey = BffKeyDerivation.CreateSecret();
            expected.Add(storeKey);
            await CreateAsync(Store, storeKey, null, CancellationToken.None);
        }

        var result = await Store.FindByClientAsync(Client, CancellationToken.None);

        var sorted = Sorted(result);
        var sortedExpected = Sorted(expected);
        Assert.Equal(sortedExpected, sorted);
    }

    [Fact]
    public async Task ForgetEndedSessionAsync_Always_RemovesOnlyThatKeyFromTheClientIndex()
    {
        await CreateAsync(Store, "store-key-1", null, CancellationToken.None);
        await CreateAsync(Store, "store-key-2", null, CancellationToken.None);

        await Store.ForgetEndedSessionAsync(Client, "store-key-1", CancellationToken.None);

        var result = await Store.FindByClientAsync(Client, CancellationToken.None);
        Assert.Equal(["store-key-2"], result);
    }

    [Fact]
    public async Task FindClientsAsync_SessionsOfTwoClients_ReturnsEachClientOnce()
    {
        var other = new BffSessionClient("default", Issuer, "client-2");
        await CreateAsync(Store, "store-key-1", null, CancellationToken.None);
        await CreateAsync(Store, "store-key-2", null, CancellationToken.None);
        await CreateAsync(Store, "store-key-3", other, CancellationToken.None);

        var result = await Store.FindClientsAsync([], CancellationToken.None);

        Assert.Equal(2, result.Count);
        Assert.Contains(Client, result);
        Assert.Contains(other, result);
    }

    [Fact]
    public async Task FindClientsAsync_ExceptedClient_SkipsIt()
    {
        await CreateAsync(Store, "store-key-1", null, CancellationToken.None);

        var result = await Store.FindClientsAsync([Client], CancellationToken.None);

        Assert.Empty(result);
    }

    [Fact]
    public async Task FindClientsAsync_MalformedMember_SkipsIt()
    {
        using var lease = BffSessionClientSerializer.Serialize(Client, out var clientValue);
        await AddClientMemberAsync("not-a-member", clientValue, CancellationToken.None);

        var result = await Store.FindClientsAsync([], CancellationToken.None);

        Assert.Empty(result);
    }

    [Fact]
    public async Task FindClientsAsync_MemberRecordOfAnotherClient_SkipsIt()
    {
        var other = new BffSessionClient("default", Issuer, "client-2");
        var member = BffStoreKeys.ClientMember(Client, Absolute);
        using var lease = BffSessionClientSerializer.Serialize(other, out var otherValue);
        await AddClientMemberAsync(member, otherValue, CancellationToken.None);

        var result = await Store.FindClientsAsync([], CancellationToken.None);

        Assert.Empty(result);
    }

    [Fact]
    public async Task FindClientsAsync_MalformedMemberRecord_SkipsIt()
    {
        var member = BffStoreKeys.ClientMember(Client, Absolute);
        await AddClientMemberAsync(member, new byte[] { 1, 2 }, CancellationToken.None);

        var result = await Store.FindClientsAsync([], CancellationToken.None);

        Assert.Empty(result);
    }

    private async ValueTask AddClientMemberAsync(
        string member,
        ReadOnlyMemory<byte> value,
        CancellationToken cancellationToken
    )
    {
        var records = Provider.GetRequiredService<IRecordService>();
        var memberKey = BffCoordination.Keyspace.CreateKey(BffStoreKeys.ClientsIndex, member);
        var lifetime = RecordLifetime.ForTimeToLive(FiveMinutes);
        await records.CreateAsync(
            memberKey,
            value,
            lifetime,
            options: null,
            CancellationToken.None
        );
    }

    #endregion

    #region Transaction Tests

    [Fact]
    public async Task TryTakeTransactionAsync_AfterAdd_ReturnsTheValueOnce()
    {
        var value = new byte[] { 4, 5, 6 };
        await Store.TryAddTransactionAsync("tx-key", value, Idle, CancellationToken.None);

        var first = await Store.TryTakeTransactionAsync("tx-key", CancellationToken.None);
        var second = await Store.TryTakeTransactionAsync("tx-key", CancellationToken.None);

        Assert.NotNull(first);
        var taken = first.Value.ToArray();
        Assert.Equal(value, taken);
        Assert.Null(second);
    }

    [Fact]
    public async Task TryAddTransactionAsync_KeyExists_ReturnsFalse()
    {
        var value = new byte[] { 4, 5, 6 };
        await Store.TryAddTransactionAsync("tx-key", value, Idle, CancellationToken.None);

        var second = await Store.TryAddTransactionAsync(
            "tx-key",
            value,
            Idle,
            CancellationToken.None
        );

        Assert.False(second);
    }

    [Fact]
    public async Task TryAddTransactionAsync_AlreadyExpired_ReturnsFalse()
    {
        var added = await Store.TryAddTransactionAsync(
            "transaction-key",
            new byte[] { 1 },
            Now,
            CancellationToken.None
        );

        Assert.False(added);
    }

    [Fact]
    public async Task TryAddTransactionAsync_ProviderFails_ThrowsStoreUnavailable()
    {
        var exception = new CoordinationException("unavailable", false, "The provider is down.");
        var records = CreateStrictMock<IRecordService>();
        records
            .Setup(x =>
                x.CreateAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(exception)
            .Verifiable(Times.Once);
        var store = CreateStoreOver(records.Object);

        var thrown = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await store.TryAddTransactionAsync(
                "transaction-key",
                new byte[] { 1 },
                Idle,
                CancellationToken.None
            )
        );

        Assert.Same(exception, thrown.InnerException);
    }

    [Fact]
    public async Task RemoveAsync_ProviderFails_ThrowsStoreUnavailable()
    {
        var exception = new CoordinationException("unavailable", false, "The provider is down.");
        var store = CreateStoreOverFailingTransactions(exception);
        var record = CreateRecord();

        var thrown = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await store.RemoveAsync("store-key", record.Metadata, CancellationToken.None)
        );

        Assert.Same(exception, thrown.InnerException);
    }

    [Fact]
    public async Task TryCreateAsync_ProviderFails_ThrowsStoreUnavailable()
    {
        var exception = new CoordinationException("unavailable", false, "The provider is down.");
        var store = CreateStoreOverFailingTransactions(exception);
        var record = CreateRecord();

        var thrown = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await store.TryCreateAsync(record, CancellationToken.None)
        );

        Assert.Same(exception, thrown.InnerException);
    }

    private DefaultBffSessionStore CreateStoreOverFailingTransactions(Exception exception)
    {
        var transactions = CreateStrictMock<ITransactionService>();
        transactions
            .Setup(x =>
                x.ExecuteAsync(
                    It.IsAny<RecordTransaction>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(exception)
            .Verifiable(Times.Once);
        var records = Provider.GetRequiredService<IRecordService>();
        var hostOptions = BffCoordination.CreateHostOptions();
        return new DefaultBffSessionStore(records, transactions.Object, hostOptions, Time);
    }

    #endregion

    #region Lease Tests

    [Fact]
    public async Task TryAcquireRefreshLeaseAsync_WhenFree_StoresTheOwnerInTheLeaseRecord()
    {
        var result = await Store.TryAcquireRefreshLeaseAsync("l1", Idle, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("l1", result.Value.LeaseKey);
        Assert.Equal(43, result.Value.Owner.Length);
        var records = Provider.GetRequiredService<IRecordService>();
        var key = BffCoordination.Keyspace.CreateKey("bff:lease:l1");
        var stored = await records.ReadAsync(key, options: null, CancellationToken.None);
        Assert.NotNull(stored);
        var expectedOwner = SecureEncoding.UTF8.GetBytes(result.Value.Owner);
        var storedOwner = stored.Value.ToArray();
        Assert.Equal(expectedOwner, storedOwner);
    }

    [Fact]
    public async Task TryAcquireRefreshLeaseAsync_WhenAnotherNodeHoldsIt_ReturnsNull()
    {
        var otherNode = CreateStore();
        var first = await Store.TryAcquireRefreshLeaseAsync("l1", Idle, CancellationToken.None);

        var second = await otherNode.TryAcquireRefreshLeaseAsync(
            "l1",
            Idle,
            CancellationToken.None
        );

        Assert.NotNull(first);
        Assert.Null(second);
    }

    [Fact]
    public async Task TryAcquireRefreshLeaseAsync_AfterTheLeaseExpires_GrantsANewOwner()
    {
        var first = await Store.TryAcquireRefreshLeaseAsync("l1", Idle, CancellationToken.None);
        Time.SetUtcNow(Idle);

        var second = await Store.TryAcquireRefreshLeaseAsync(
            "l1",
            Absolute,
            CancellationToken.None
        );

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first.Value.Owner, second.Value.Owner);
    }

    [Fact]
    public async Task TryAcquireRefreshLeaseAsync_AlreadyExpired_ReturnsNull()
    {
        var result = await Store.TryAcquireRefreshLeaseAsync("l1", Now, CancellationToken.None);

        var held = await Store.IsRefreshLeaseHeldAsync("l1", CancellationToken.None);
        Assert.Null(result);
        Assert.False(held);
    }

    [Fact]
    public async Task TryAcquireRefreshLeaseAsync_ProviderFails_ThrowsStoreUnavailable()
    {
        var exception = new CoordinationException("unavailable", false, "The provider is down.");
        var records = CreateStrictMock<IRecordService>();
        records
            .Setup(x =>
                x.CreateAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(exception);
        var store = CreateStoreOver(records.Object);

        var thrown = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await store.TryAcquireRefreshLeaseAsync("l1", Idle, CancellationToken.None)
        );

        Assert.Same(exception, thrown.InnerException);
    }

    [Fact]
    public async Task IsRefreshLeaseHeldAsync_Held_ReturnsTrue()
    {
        await Store.TryAcquireRefreshLeaseAsync("l1", Idle, CancellationToken.None);

        var result = await Store.IsRefreshLeaseHeldAsync("l1", CancellationToken.None);

        Assert.True(result);
    }

    [Fact]
    public async Task IsRefreshLeaseHeldAsync_Absent_ReturnsFalse()
    {
        var result = await Store.IsRefreshLeaseHeldAsync("l1", CancellationToken.None);

        Assert.False(result);
    }

    [Fact]
    public async Task ReleaseRefreshLeaseAsync_ByItsOwner_DeletesTheLease()
    {
        var lease = await Store.TryAcquireRefreshLeaseAsync("l1", Idle, CancellationToken.None);
        Assert.NotNull(lease);

        await Store.ReleaseRefreshLeaseAsync(lease.Value, CancellationToken.None);

        var held = await Store.IsRefreshLeaseHeldAsync("l1", CancellationToken.None);
        Assert.False(held);
    }

    [Fact]
    public async Task ReleaseRefreshLeaseAsync_ByAnotherOwner_KeepsTheLease()
    {
        await Store.TryAcquireRefreshLeaseAsync("l1", Idle, CancellationToken.None);

        await Store.ReleaseRefreshLeaseAsync(
            new BffRefreshLease("l1", "owner-1"),
            CancellationToken.None
        );

        var held = await Store.IsRefreshLeaseHeldAsync("l1", CancellationToken.None);
        Assert.True(held);
    }

    [Fact]
    public async Task ReleaseRefreshLeaseAsync_NotHeld_DoesNothing()
    {
        var lease = new BffRefreshLease("l1", "owner-1");

        await Store.ReleaseRefreshLeaseAsync(lease, CancellationToken.None);

        var held = await Store.IsRefreshLeaseHeldAsync("l1", CancellationToken.None);
        Assert.False(held);
    }

    [Fact]
    public async Task ReleaseRefreshLeaseAsync_AfterAnotherNodeTookTheExpiredLease_KeepsItsLease()
    {
        var otherNode = CreateStore();
        var first = await Store.TryAcquireRefreshLeaseAsync("l1", Idle, CancellationToken.None);
        Assert.NotNull(first);
        Time.SetUtcNow(Idle);
        var second = await otherNode.TryAcquireRefreshLeaseAsync(
            "l1",
            Absolute,
            CancellationToken.None
        );
        Assert.NotNull(second);

        await Store.ReleaseRefreshLeaseAsync(first.Value, CancellationToken.None);

        var held = await otherNode.IsRefreshLeaseHeldAsync("l1", CancellationToken.None);
        Assert.True(held);
    }

    [Fact]
    public async Task ReleaseRefreshLeaseAsync_RetakenByAnotherNodeAfterTheRead_KeepsItsLease()
    {
        var first = await Store.TryAcquireRefreshLeaseAsync("l1", Idle, CancellationToken.None);
        Assert.NotNull(first);
        var inner = Provider.GetRequiredService<IRecordService>();
        var otherNode = CreateStore();
        var records = CreateStrictMock<IRecordService>();
        records
            .Setup(x =>
                x.ReadAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                async (CoordinationKey key, OperationOptions? options, CancellationToken token) =>
                {
                    var read = await inner.ReadAsync(key, options, token);
                    Time.SetUtcNow(Idle);
                    await otherNode.TryAcquireRefreshLeaseAsync("l1", Absolute, token);
                    return read;
                }
            )
            .Verifiable(Times.Once);
        records
            .Setup(x =>
                x.CompareAndDeleteAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<Revision>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    CoordinationKey key,
                    Revision revision,
                    OperationOptions? options,
                    CancellationToken token
                ) => inner.CompareAndDeleteAsync(key, revision, options, token)
            )
            .Verifiable(Times.Once);
        var store = CreateStoreOver(records.Object);

        await store.ReleaseRefreshLeaseAsync(first.Value, CancellationToken.None);

        var held = await otherNode.IsRefreshLeaseHeldAsync("l1", CancellationToken.None);
        Assert.True(held);
        records.Verify();
    }

    [Fact]
    public async Task ReleaseRefreshLeaseAsync_WhenTheStoreTimesOut_ThrowsStoreUnavailable()
    {
        var timeout = new TaskCanceledException("timed out");
        var store = CreateFailingStore(timeout);
        var lease = new BffRefreshLease("l1", "owner-1");

        var exception = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await store.ReleaseRefreshLeaseAsync(lease, CancellationToken.None)
        );

        Assert.Same(timeout, exception.InnerException);
    }

    [Fact]
    public async Task ReleaseRefreshLeaseAsync_WhenTheCallerCancels_ThrowsOperationCanceled()
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        var cancellationToken = cancellationTokenSource.Token;
        await cancellationTokenSource.CancelAsync();
        var cancellation = new OperationCanceledException(cancellationToken);
        var store = CreateFailingStore(cancellation);
        var lease = new BffRefreshLease("l1", "owner-1");

        var exception = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await store.ReleaseRefreshLeaseAsync(lease, cancellationToken)
        );

        Assert.Same(cancellation, exception);
    }

    #endregion

    #region BffStoreKeys Tests

    [Fact]
    public void SessionIdIndex_DifferentSplit_ReturnsDifferentKeys()
    {
        var first = BffStoreKeys.SessionIdIndex("ab", "c");
        var second = BffStoreKeys.SessionIdIndex("a", "bc");

        Assert.NotEqual(first, second);
        Assert.StartsWith("bff:sid:", first);
        Assert.StartsWith("bff:sub:", BffStoreKeys.SubjectIndex("ab", "c"));
    }

    #endregion
}
