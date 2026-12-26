// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.Bff.Tests.Coordination;
using NCode.Identity.Bff.Tokens;
using Xunit;

namespace NCode.Identity.Bff.Tests.Tokens;

public class BffRefreshLeasesTests : BaseTests, IAsyncLifetime
{
    private static TimeSpan Duration { get; } = TimeSpan.FromSeconds(40);

    private static DateTimeOffset Now { get; } = new(2026, 1, 2, 5, 0, 0, TimeSpan.Zero);

    private static TimeSpan PastTheLease { get; } = TimeSpan.FromSeconds(41);

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private ServiceProvider Provider { get; }

    public BffRefreshLeasesTests() =>
        Provider = BffCoordination.CreateServiceProvider(TimeProvider);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            base.Dispose(disposing);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await Provider.DisposeAsync();
    }

    #region TryAcquireAsync Tests

    [Fact]
    public async Task TryAcquireAsync_ProviderFails_ThrowsStoreUnavailable()
    {
        var failure = CreateFailure();
        var mockLeases = CreateStrictMock<ILeaseService>();
        mockLeases
            .Setup(x =>
                x.TryAcquireAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<LeaseTerms>(),
                    null,
                    CancellationToken.None
                )
            )
            .Returns(() => ValueTask.FromException<LeaseAcquireResult>(failure))
            .Verifiable();
        var node = CreateNode(mockLeases.Object);

        var exception = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await node.TryAcquireAsync(
                "store-key",
                "refresh-token",
                Duration,
                CancellationToken.None
            )
        );

        Assert.Same(failure, exception.InnerException);
    }

    #endregion

    #region TryAdmitAsync Tests

    [Fact]
    public async Task TryAdmitAsync_LeasePassedToAnotherThatReachedTheFence_RefusesTheStaleHolder()
    {
        var (node, other) = (CreateNode(), CreateNode());
        var stale = await AcquireAsync(node, CancellationToken.None);
        TimeProvider.Advance(PastTheLease);
        var newer = await AcquireAsync(other, CancellationToken.None);

        var newerAdmitted = await other.TryAdmitAsync(newer, CancellationToken.None);
        var staleAdmitted = await node.TryAdmitAsync(stale, CancellationToken.None);

        Assert.True(newerAdmitted);
        Assert.False(staleAdmitted);
    }

    [Fact]
    public async Task TryAdmitAsync_LeasePassedToAnotherThatHasNotReachedTheFence_RefusesTheStaleHolder()
    {
        var (node, other) = (CreateNode(), CreateNode());
        var stale = await AcquireAsync(node, CancellationToken.None);
        TimeProvider.Advance(PastTheLease);
        var newer = await AcquireAsync(other, CancellationToken.None);

        var staleAdmitted = await node.TryAdmitAsync(stale, CancellationToken.None);
        var newerAdmitted = await other.TryAdmitAsync(newer, CancellationToken.None);

        Assert.False(staleAdmitted);
        Assert.True(newerAdmitted);
    }

    [Fact]
    public async Task TryAdmitAsync_LeaseReleasedThenAcquiredAgain_AdmitsTheNewHolder()
    {
        var node = CreateNode();
        var first = await AcquireAsync(node, CancellationToken.None);
        var firstAdmitted = await node.TryAdmitAsync(first, CancellationToken.None);
        await node.ReleaseAsync(first, CancellationToken.None);

        var second = await AcquireAsync(node, CancellationToken.None);
        var secondAdmitted = await node.TryAdmitAsync(second, CancellationToken.None);

        Assert.True(firstAdmitted);
        Assert.True(secondAdmitted);
    }

    [Fact]
    public async Task TryAdmitAsync_FenceHoldsAGreaterToken_RefusesTheHolder()
    {
        var node = CreateNode();
        var hold = await AcquireAsync(node, CancellationToken.None);
        await CreateFenceAsync(long.MaxValue, CancellationToken.None);

        var admitted = await node.TryAdmitAsync(hold, CancellationToken.None);

        Assert.False(admitted);
    }

    [Fact]
    public async Task TryAdmitAsync_TwoNodesConcurrently_AdmitsOne()
    {
        var (node, other) = (CreateNode(), CreateNode());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = TryAcquireAndAdmitAsync(node, gate.Task, CancellationToken.None).AsTask();
        var second = TryAcquireAndAdmitAsync(other, gate.Task, CancellationToken.None).AsTask();

        gate.SetResult();
        var admitted = await Task.WhenAll(first, second);

        Assert.Single(admitted, x => x);
    }

    [Fact]
    public async Task TryAdmitAsync_CreateConflictsOnce_RetriesAndAdmits()
    {
        var node = CreateNode();
        var hold = await AcquireAsync(node, CancellationToken.None);
        var conflicting = CreateConflictingNode(createConflicts: 1, swapConflicts: 0);

        var admitted = await conflicting.TryAdmitAsync(hold, CancellationToken.None);

        Assert.True(admitted);
    }

    [Fact]
    public async Task TryAdmitAsync_SwapConflictsOnce_RetriesAndAdmits()
    {
        var (node, other) = (CreateNode(), CreateNode());
        var stale = await AcquireAsync(node, CancellationToken.None);
        await node.TryAdmitAsync(stale, CancellationToken.None);
        TimeProvider.Advance(PastTheLease);
        var newer = await AcquireAsync(other, CancellationToken.None);
        var conflicting = CreateConflictingNode(createConflicts: 0, swapConflicts: 1);

        var admitted = await conflicting.TryAdmitAsync(newer, CancellationToken.None);

        Assert.True(admitted);
    }

    [Fact]
    public async Task TryAdmitAsync_CreateKeepsConflicting_ThrowsStoreUnavailable()
    {
        var node = CreateNode();
        var hold = await AcquireAsync(node, CancellationToken.None);
        var conflicting = CreateConflictingNode(createConflicts: 3, swapConflicts: 0);

        await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await conflicting.TryAdmitAsync(hold, CancellationToken.None)
        );
    }

    [Fact]
    public async Task TryAdmitAsync_SwapKeepsConflicting_ThrowsStoreUnavailable()
    {
        var (node, other) = (CreateNode(), CreateNode());
        var stale = await AcquireAsync(node, CancellationToken.None);
        await node.TryAdmitAsync(stale, CancellationToken.None);
        TimeProvider.Advance(PastTheLease);
        var newer = await AcquireAsync(other, CancellationToken.None);
        var conflicting = CreateConflictingNode(createConflicts: 0, swapConflicts: 3);

        await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await conflicting.TryAdmitAsync(newer, CancellationToken.None)
        );
    }

    [Fact]
    public async Task TryAdmitAsync_RenewFails_ThrowsStoreUnavailable()
    {
        var node = CreateNode();
        var hold = await AcquireAsync(node, CancellationToken.None);
        var failure = CreateFailure();
        var mockLeases = CreateStrictMock<ILeaseService>();
        mockLeases
            .Setup(x =>
                x.RenewAsync(
                    It.IsAny<LeaseGrant>(),
                    It.IsAny<TimeToLive>(),
                    null,
                    CancellationToken.None
                )
            )
            .Returns(() => ValueTask.FromException<bool>(failure))
            .Verifiable();
        var failing = CreateNode(mockLeases.Object);

        var exception = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await failing.TryAdmitAsync(hold, CancellationToken.None)
        );

        Assert.Same(failure, exception.InnerException);
    }

    [Fact]
    public async Task TryAdmitAsync_FenceReadFails_ThrowsStoreUnavailable()
    {
        var node = CreateNode();
        var hold = await AcquireAsync(node, CancellationToken.None);
        var failure = CreateFailure();
        var mockRecords = CreateStrictMock<IRecordService>();
        mockRecords
            .Setup(x => x.ReadAsync(It.IsAny<CoordinationKey>(), null, CancellationToken.None))
            .Returns(() => ValueTask.FromException<StoredRecord?>(failure))
            .Verifiable();
        var failing = CreateNode(records: mockRecords.Object);

        var exception = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await failing.TryAdmitAsync(hold, CancellationToken.None)
        );

        Assert.Same(failure, exception.InnerException);
    }

    #endregion

    #region ReleaseAsync Tests

    [Fact]
    public async Task ReleaseAsync_LeasePassedToAnother_LeavesTheNewerLease()
    {
        var (node, other) = (CreateNode(), CreateNode());
        var stale = await AcquireAsync(node, CancellationToken.None);
        TimeProvider.Advance(PastTheLease);
        await AcquireAsync(other, CancellationToken.None);

        await node.ReleaseAsync(stale, CancellationToken.None);

        var hold = await node.TryAcquireAsync(
            "store-key",
            "refresh-token",
            Duration,
            CancellationToken.None
        );

        Assert.Null(hold);
    }

    [Fact]
    public async Task ReleaseAsync_ProviderFails_ThrowsStoreUnavailable()
    {
        var node = CreateNode();
        var hold = await AcquireAsync(node, CancellationToken.None);
        var failure = CreateFailure();
        var mockLeases = CreateStrictMock<ILeaseService>();
        mockLeases
            .Setup(x => x.ReleaseAsync(It.IsAny<LeaseGrant>(), null, CancellationToken.None))
            .Returns(() => ValueTask.FromException<bool>(failure))
            .Verifiable();
        var failing = CreateNode(mockLeases.Object);

        var exception = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await failing.ReleaseAsync(hold, CancellationToken.None)
        );

        Assert.Same(failure, exception.InnerException);
    }

    #endregion

    #region Scaffolding

    private static CoordinationException CreateFailure() =>
        new(CoordinationErrorCodes.Unavailable, false, "Unavailable.");

    // Two instances over one provider act as two nodes that share it.
    private BffRefreshLeases CreateNode(
        ILeaseService? leases = null,
        IRecordService? records = null
    )
    {
        leases ??= Provider.GetRequiredService<ILeaseService>();
        records ??= Provider.GetRequiredService<IRecordService>();
        var hostOptions = BffCoordination.CreateHostOptions();
        return new BffRefreshLeases(leases, records, hostOptions);
    }

    // a node whose fence writes conflict the given number of times before they reach the shared provider
    private BffRefreshLeases CreateConflictingNode(int createConflicts, int swapConflicts)
    {
        var inner = Provider.GetRequiredService<IRecordService>();
        var mockRecords = CreateStrictMock<IRecordService>();
        mockRecords
            .Setup(x => x.ReadAsync(It.IsAny<CoordinationKey>(), null, CancellationToken.None))
            .Returns(
                (CoordinationKey key, OperationOptions? options, CancellationToken token) =>
                    inner.ReadAsync(key, options, token)
            )
            .Verifiable(Times.AtLeastOnce);

        var creates = 0;
        mockRecords
            .Setup(x =>
                x.CreateAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    null,
                    CancellationToken.None
                )
            )
            .Returns(
                (
                    CoordinationKey key,
                    ReadOnlyMemory<byte> value,
                    RecordLifetime lifetime,
                    OperationOptions? options,
                    CancellationToken token
                ) =>
                    ++creates <= createConflicts
                        ? ValueTask.FromResult(RecordWriteResult.Conflict)
                        : inner.CreateAsync(key, value, lifetime, options, token)
            )
            .Verifiable(Times.AtMost(int.MaxValue));

        var swaps = 0;
        mockRecords
            .Setup(x =>
                x.CompareAndSwapAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<Revision>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    null,
                    CancellationToken.None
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
                ) =>
                    ++swaps <= swapConflicts
                        ? ValueTask.FromResult(RecordWriteResult.Conflict)
                        : inner.CompareAndSwapAsync(key, revision, value, lifetime, options, token)
            )
            .Verifiable(Times.AtMost(int.MaxValue));

        return CreateNode(records: mockRecords.Object);
    }

    private async ValueTask CreateFenceAsync(long fencingToken, CancellationToken cancellationToken)
    {
        var records = Provider.GetRequiredService<IRecordService>();
        var hostOptions = BffCoordination.CreateHostOptions();
        var keyspace = new Keyspace(
            hostOptions.Value.Cluster,
            [.. hostOptions.Value.KeyspaceSegments, "bff"]
        );
        var key = keyspace.CreateKey(
            "refresh-fence",
            "store-key",
            BffKeyDerivation.Fingerprint("refresh-token")
        );
        var value = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(value, fencingToken);
        var lifetime = RecordLifetime.ForTimeToLive(new TimeToLive(TimeSpan.FromMinutes(5)));
        var created = await records.CreateAsync(key, value, lifetime, null, cancellationToken);
        Assert.True(created.IsWritten);
    }

    private static async ValueTask<BffRefreshHold> AcquireAsync(
        BffRefreshLeases node,
        CancellationToken cancellationToken
    )
    {
        var hold = await node.TryAcquireAsync(
            "store-key",
            "refresh-token",
            Duration,
            cancellationToken
        );
        Assert.NotNull(hold);
        return hold;
    }

    private static async ValueTask<bool> TryAcquireAndAdmitAsync(
        BffRefreshLeases node,
        Task gate,
        CancellationToken cancellationToken
    )
    {
        await gate;
        var hold = await node.TryAcquireAsync(
            "store-key",
            "refresh-token",
            Duration,
            cancellationToken
        );
        return hold is not null && await node.TryAdmitAsync(hold, cancellationToken);
    }

    #endregion
}
