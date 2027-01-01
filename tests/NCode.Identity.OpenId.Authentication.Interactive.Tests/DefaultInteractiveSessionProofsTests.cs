// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Tenants;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class DefaultInteractiveSessionProofsTests : IAsyncLifetime
{
    private const string SessionId = "session-1";

    private static DateTimeOffset Now { get; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static TimeSpan RaceTimeout { get; } = TimeSpan.FromSeconds(30);

    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private FakeTimeProvider TimeProvider { get; } = new(Now);
    private FakeLogger<DefaultInteractiveSessionProofs> Logger { get; } = new();
    private ServiceProvider CoordinationServices { get; }
    private DefaultInteractiveSessionProofs Proofs { get; }

    public DefaultInteractiveSessionProofsTests()
    {
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<TimeProvider>(TimeProvider);
        serviceCollection.AddLogging();
        serviceCollection.AddMetrics();
        serviceCollection.AddCoordination(builder =>
            builder.AddInProcessProvider().UseSingleNode().Bind(binding)
        );
        CoordinationServices = serviceCollection.BuildServiceProvider();
        Proofs = CreateProofs(CoordinationServices.GetRequiredService<IRecordService>());
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        MockRepository.Verify();
        await CoordinationServices.DisposeAsync();
    }

    private DefaultInteractiveSessionProofs CreateProofs(IRecordService recordService)
    {
        var hostOptions = new CoordinationHostOptions { Cluster = "openid" };
        return new DefaultInteractiveSessionProofs(
            recordService,
            Options.Create(hostOptions),
            TimeProvider,
            Logger
        );
    }

    private OpenIdContext CreateContext(string tenantId = "tenant-1")
    {
        var mockTenant = MockRepository.Create<OpenIdTenant>();
        mockTenant.SetupGet(x => x.TenantId).Returns(tenantId).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        return mockContext.Object;
    }

    // Proofs over a store whose record holds this text. The strict mock refuses every write of it.
    private DefaultInteractiveSessionProofs CreateProofsOverRecord(string text)
    {
        var value = SecureEncoding.UTF8.GetBytes(text);
        var mockRecordService = MockRepository.Create<IRecordService>();
        mockRecordService
            .Setup(x =>
                x.ReadAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (CoordinationKey key, OperationOptions? _, CancellationToken _) =>
                    new StoredRecord(key, value, new Revision(1))
            )
            .Verifiable();
        return CreateProofs(mockRecordService.Object);
    }

    // Proofs over a store that still holds the record of a proof this node's clock has ended.
    private DefaultInteractiveSessionProofs CreateProofsOverEndedProof()
    {
        var text = JsonSerializer.Serialize(
            new InteractiveSessionProof(Now, HasFactor: true),
            InteractiveSessionProofJsonContext.Default.InteractiveSessionProof
        );
        return CreateProofsOverRecord(text);
    }

    // The records of the provider behind a gate: the first reads, one of each racing call, are held until each of them
    // has its record, so every racing call swaps the same revision and all but one lose.
    private IRecordService CreateRacingRecords(int racers, Times reads)
    {
        var inner = CoordinationServices.GetRequiredService<IRecordService>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readCount = 0;
        var mockRecordService = MockRepository.Create<IRecordService>();
        mockRecordService
            .Setup(x =>
                x.ReadAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .Returns(
                async (
                    CoordinationKey key,
                    OperationOptions? options,
                    CancellationToken cancellationToken
                ) =>
                {
                    var stored = await inner.ReadAsync(key, options, cancellationToken);
                    if (Interlocked.Increment(ref readCount) == racers)
                        gate.SetResult();

                    await gate.Task;
                    return stored;
                }
            )
            .Verifiable(reads);
        mockRecordService
            .Setup(x =>
                x.CompareAndSwapAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<Revision>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    null,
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
                    CancellationToken cancellationToken
                ) =>
                    inner.CompareAndSwapAsync(
                        key,
                        revision,
                        value,
                        lifetime,
                        options,
                        cancellationToken
                    )
            )
            .Verifiable();
        return mockRecordService.Object;
    }

    #region StartAsync Tests

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartAsync_Always_KeepsAProofOfFiveMinutes(bool hasFactor)
    {
        var context = CreateContext();

        await Proofs.StartAsync(context, SessionId, hasFactor, CancellationToken.None);

        var proof = await Proofs.GetOrDefaultAsync(context, SessionId, CancellationToken.None);
        Assert.Equal(new InteractiveSessionProof(Now.AddMinutes(5), hasFactor), proof);
    }

    [Fact]
    public async Task StartAsync_SessionWithAProof_ReplacesIt()
    {
        var context = CreateContext();
        await Proofs.StartAsync(context, SessionId, hasFactor: true, CancellationToken.None);
        TimeProvider.Advance(TimeSpan.FromMinutes(4));

        await Proofs.StartAsync(context, SessionId, hasFactor: false, CancellationToken.None);

        var proof = await Proofs.GetOrDefaultAsync(context, SessionId, CancellationToken.None);
        Assert.Equal(new InteractiveSessionProof(Now.AddMinutes(9), HasFactor: false), proof);
    }

    [Fact]
    public async Task StartAsync_EachWriteLost_ThrowsAfterThreeAttempts()
    {
        var mockRecordService = MockRepository.Create<IRecordService>();
        mockRecordService
            .Setup(x =>
                x.CreateAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(RecordWriteResult.Conflict)
            .Verifiable(Times.Exactly(3));
        mockRecordService
            .Setup(x =>
                x.TakeAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync((StoredRecord?)null)
            .Verifiable(Times.Exactly(3));
        var proofs = CreateProofs(mockRecordService.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await proofs.StartAsync(
                CreateContext(),
                SessionId,
                hasFactor: true,
                CancellationToken.None
            )
        );
    }

    #endregion

    #region GetOrDefaultAsync Tests

    [Theory]
    [InlineData("tenant-1", "session-2")]
    [InlineData("tenant-2", SessionId)]
    public async Task GetOrDefaultAsync_AnotherSessionOrTenant_ReturnsNull(
        string tenantId,
        string sessionId
    )
    {
        await Proofs.StartAsync(
            CreateContext(),
            SessionId,
            hasFactor: true,
            CancellationToken.None
        );

        Assert.Null(
            await Proofs.GetOrDefaultAsync(
                CreateContext(tenantId),
                sessionId,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task GetOrDefaultAsync_JustBeforeFiveMinutes_ReturnsTheProof()
    {
        var context = CreateContext();
        await Proofs.StartAsync(context, SessionId, hasFactor: true, CancellationToken.None);
        TimeProvider.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromTicks(1));

        var proof = await Proofs.GetOrDefaultAsync(context, SessionId, CancellationToken.None);

        Assert.Equal(new InteractiveSessionProof(Now.AddMinutes(5), HasFactor: true), proof);
    }

    [Fact]
    public async Task GetOrDefaultAsync_AfterFiveMinutes_ReturnsNull()
    {
        var context = CreateContext();
        await Proofs.StartAsync(context, SessionId, hasFactor: true, CancellationToken.None);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));

        Assert.Null(await Proofs.GetOrDefaultAsync(context, SessionId, CancellationToken.None));
    }

    [Fact]
    public async Task GetOrDefaultAsync_EndedProofTheStoreStillHolds_ReturnsNull()
    {
        var proofs = CreateProofsOverEndedProof();

        var proof = await proofs.GetOrDefaultAsync(
            CreateContext(),
            SessionId,
            CancellationToken.None
        );

        Assert.Null(proof);
        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("not JSON")]
    public async Task GetOrDefaultAsync_MalformedRecord_LogsItAndReturnsNull(string text)
    {
        var proofs = CreateProofsOverRecord(text);

        Assert.Null(
            await proofs.GetOrDefaultAsync(CreateContext(), SessionId, CancellationToken.None)
        );
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(41002, record.Id.Id);
        Assert.Equal(LogLevel.Warning, record.Level);
    }

    #endregion

    #region UpdateAsync Tests

    [Fact]
    public async Task UpdateAsync_SessionWithAProof_ChangesIt()
    {
        var context = CreateContext();
        await Proofs.StartAsync(context, SessionId, hasFactor: false, CancellationToken.None);

        await Proofs.UpdateAsync(
            context,
            SessionId,
            proof => proof with { HasFactor = true },
            CancellationToken.None
        );

        var updated = await Proofs.GetOrDefaultAsync(context, SessionId, CancellationToken.None);
        Assert.Equal(new InteractiveSessionProof(Now.AddMinutes(5), HasFactor: true), updated);
    }

    [Fact]
    public async Task UpdateAsync_ChangeThatNamesALaterEnd_NeverExtendsTheProof()
    {
        var context = CreateContext();
        await Proofs.StartAsync(context, SessionId, hasFactor: false, CancellationToken.None);
        TimeProvider.Advance(TimeSpan.FromMinutes(2));

        await Proofs.UpdateAsync(
            context,
            SessionId,
            proof => proof with { ExpiresWhen = Now.AddHours(1) },
            CancellationToken.None
        );

        TimeProvider.Advance(TimeSpan.FromMinutes(3));
        Assert.Null(await Proofs.GetOrDefaultAsync(context, SessionId, CancellationToken.None));
    }

    [Fact]
    public async Task UpdateAsync_EndedProofTheStoreStillHolds_LeavesItAlone()
    {
        var proofs = CreateProofsOverEndedProof();
        var isUpdated = false;

        await proofs.UpdateAsync(
            CreateContext(),
            SessionId,
            proof =>
            {
                isUpdated = true;
                return proof;
            },
            CancellationToken.None
        );

        Assert.False(isUpdated);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("not JSON")]
    public async Task UpdateAsync_MalformedRecord_LeavesItAlone(string text)
    {
        var proofs = CreateProofsOverRecord(text);
        var isUpdated = false;

        await proofs.UpdateAsync(
            CreateContext(),
            SessionId,
            proof =>
            {
                isUpdated = true;
                return proof;
            },
            CancellationToken.None
        );

        Assert.False(isUpdated);
    }

    [Fact]
    public async Task UpdateAsync_SessionWithoutAProof_StartsNone()
    {
        var context = CreateContext();

        await Proofs.UpdateAsync(
            context,
            SessionId,
            proof => proof with { HasFactor = true },
            CancellationToken.None
        );

        Assert.Null(await Proofs.GetOrDefaultAsync(context, SessionId, CancellationToken.None));
    }

    [Fact]
    public async Task UpdateAsync_RacingUpdates_KeepsEachOne()
    {
        var context = CreateContext();
        await Proofs.StartAsync(context, SessionId, hasFactor: false, CancellationToken.None);

        // Each update reads the proof once, and the one that loses the first swap reads it again.
        var proofs = CreateProofs(CreateRacingRecords(racers: 2, Times.Exactly(3)));
        var completesFactor = proofs.UpdateAsync(
            context,
            SessionId,
            proof => proof with { HasFactor = true },
            CancellationToken.None
        );
        var asksForFactor = proofs.UpdateAsync(
            context,
            SessionId,
            proof => proof with { PendingKind = "totp", PendingFlowId = "flow-1" },
            CancellationToken.None
        );
        await Task.WhenAll(completesFactor.AsTask(), asksForFactor.AsTask()).WaitAsync(RaceTimeout);

        var updated = await Proofs.GetOrDefaultAsync(context, SessionId, CancellationToken.None);
        Assert.Equal(
            new InteractiveSessionProof(Now.AddMinutes(5), HasFactor: true, "totp", "flow-1"),
            updated
        );
    }

    [Fact]
    public async Task UpdateAsync_LostSwap_ChangesTheProofThatTheOtherRequestWrote()
    {
        var first = JsonSerializer.SerializeToUtf8Bytes(
            new InteractiveSessionProof(Now.AddMinutes(5), HasFactor: false),
            InteractiveSessionProofJsonContext.Default.InteractiveSessionProof
        );
        var second = JsonSerializer.SerializeToUtf8Bytes(
            new InteractiveSessionProof(Now.AddMinutes(5), HasFactor: false, "totp", "flow-1"),
            InteractiveSessionProofJsonContext.Default.InteractiveSessionProof
        );
        var swaps = 0;
        byte[]? written = null;
        var mockRecordService = MockRepository.Create<IRecordService>();
        mockRecordService
            .Setup(x =>
                x.ReadAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (CoordinationKey key, OperationOptions? _, CancellationToken _) =>
                    new StoredRecord(key, swaps == 0 ? first : second, new Revision(swaps + 1))
            )
            .Verifiable(Times.Exactly(2));
        mockRecordService
            .Setup(x =>
                x.CompareAndSwapAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<Revision>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    CoordinationKey _,
                    Revision _,
                    ReadOnlyMemory<byte> value,
                    RecordLifetime _,
                    OperationOptions? _,
                    CancellationToken _
                ) =>
                {
                    written = value.ToArray();
                    return ++swaps == 1
                        ? RecordWriteResult.Conflict
                        : RecordWriteResult.Written(new Revision(3));
                }
            )
            .Verifiable(Times.Exactly(2));
        var proofs = CreateProofs(mockRecordService.Object);

        await proofs.UpdateAsync(
            CreateContext(),
            SessionId,
            proof => proof with { HasFactor = true },
            CancellationToken.None
        );

        Assert.NotNull(written);
        Assert.Equal(
            new InteractiveSessionProof(Now.AddMinutes(5), HasFactor: true, "totp", "flow-1"),
            JsonSerializer.Deserialize(
                written,
                InteractiveSessionProofJsonContext.Default.InteractiveSessionProof
            )
        );
    }

    [Fact]
    public async Task UpdateAsync_EachSwapLost_ThrowsAfterThreeAttempts()
    {
        var value = JsonSerializer.SerializeToUtf8Bytes(
            new InteractiveSessionProof(Now.AddMinutes(5), HasFactor: false),
            InteractiveSessionProofJsonContext.Default.InteractiveSessionProof
        );
        var mockRecordService = MockRepository.Create<IRecordService>();
        mockRecordService
            .Setup(x =>
                x.ReadAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (CoordinationKey key, OperationOptions? _, CancellationToken _) =>
                    new StoredRecord(key, value, new Revision(1))
            )
            .Verifiable(Times.Exactly(3));
        mockRecordService
            .Setup(x =>
                x.CompareAndSwapAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<Revision>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(RecordWriteResult.Conflict)
            .Verifiable(Times.Exactly(3));
        var proofs = CreateProofs(mockRecordService.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await proofs.UpdateAsync(
                CreateContext(),
                SessionId,
                proof => proof with { HasFactor = true },
                CancellationToken.None
            )
        );
    }

    #endregion
}
