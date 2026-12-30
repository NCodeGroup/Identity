// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.Dispatch.Logging;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Dispatch.Outbox;
using NCode.Identity.Json;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.Dispatch;

public class OutboxJobDrainerTests : BaseTests, IAsyncLifetime
{
    private const string KindName = "outbox-test";
    private const string TenantId = "tenant-a";
    private const string ProtectedPayload = "protected-payload";
    private const string Endpoint = "https://example.test";

    private static DateTimeOffset Now { get; } = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
    private static TimeSpan PollInterval { get; } = TimeSpan.FromSeconds(5);
    private static TimeSpan WaitTimeout { get; } = TimeSpan.FromSeconds(5);

    private sealed record SampleJob : IDispatchJob
    {
        public required string Endpoint { get; init; }
    }

    private sealed class SampleHandler : IDispatchJobHandler<SampleJob>
    {
        public ValueTask HandleAsync(
            SampleJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    private sealed class FakeRunner : IDispatchJobRunner
    {
        public Exception? Failure { get; set; }
        public bool RunsTheKind { get; set; } = true;
        public Action? OnRun { get; set; }
        public List<DispatchContext> Contexts { get; } = [];

        public bool CanRun(DispatchJobKind kind) => RunsTheKind;

        public ValueTask RunAsync(
            DispatchJobKind kind,
            IDispatchJob job,
            DispatchContext context,
            string? tenantId,
            CancellationToken cancellationToken
        )
        {
            Contexts.Add(context);
            OnRun?.Invoke();
            return Failure is null ? ValueTask.CompletedTask : ValueTask.FromException(Failure);
        }
    }

    public OutboxJobDrainerTests()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddPersistedPayloadSerializer();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddDispatchJobHandler<SampleJob, SampleHandler>(KindName);
        Provider = serviceCollection.BuildServiceProvider();
        KindRegistry = Provider.GetRequiredService<IDispatchJobKindRegistry>();
        PayloadSerializer = Provider.GetRequiredService<IPersistedPayloadSerializer>();

        MockFactory = CreateStrictMock<IStoreManagerFactory>();
        MockUnitOfWork = CreateStrictMock<IStoreManager>();
        MockStore = CreateStrictMock<IDispatchJobStore>();
        MockProtector = CreateStrictMock<IDispatchPayloadProtector>();
    }

    private ServiceProvider Provider { get; }
    private IDispatchJobKindRegistry KindRegistry { get; }
    private IPersistedPayloadSerializer PayloadSerializer { get; }
    private Mock<IStoreManagerFactory> MockFactory { get; }
    private Mock<IStoreManager> MockUnitOfWork { get; }
    private Mock<IDispatchJobStore> MockStore { get; }
    private Mock<IDispatchPayloadProtector> MockProtector { get; }
    private FakeRunner Runner { get; } = new();
    private FakeTimeProvider Time { get; } = new(Now);
    private FakeLogger<OutboxJobDrainer> Logger { get; } = new();
    private Guid JobId { get; } = Guid.NewGuid();
    private Guid ClaimToken { get; } = Guid.NewGuid();
    private List<TimeSpan> Delays { get; } = [];

    private DispatchDrainOptions Options { get; } =
        new()
        {
            Enabled = true,
            MaxConcurrentJobs = 4,
            PollInterval = PollInterval,
        };

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await Provider.DisposeAsync();

    private OutboxJobDrainer CreateDrainer(
        IDispatchJobKindRegistry kindRegistry,
        TimeProvider timeProvider
    ) =>
        new(
            MockFactory.Object,
            kindRegistry,
            PayloadSerializer,
            MockProtector.Object,
            Runner,
            Microsoft.Extensions.Options.Options.Create(Options),
            timeProvider,
            Logger
        );

    private OutboxJobDrainer CreateDrainer() => CreateDrainer(KindRegistry, Time);

    private void SetupUnitsOfWork(int count)
    {
        MockFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockUnitOfWork.Object)
            .Verifiable(Times.Exactly(count));
        MockUnitOfWork
            .Setup(x => x.GetStore<IDispatchJobStore>())
            .Returns(MockStore.Object)
            .Verifiable(Times.Exactly(count));
        MockUnitOfWork
            .Setup(x => x.DisposeAsync())
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(count));
    }

    private void SetupClaim(int attempt, DispatchOptions? options = null)
    {
        var record = new DispatchJobRecord
        {
            Id = JobId,
            Kind = KindName,
            TenantId = TenantId,
            ProtectedPayload = ProtectedPayload,
            Options = options ?? new DispatchOptions { MaxAttempts = 3 },
            DueWhen = DateTimeOffset.UnixEpoch,
            CreatedWhen = DateTimeOffset.UnixEpoch,
        };
        var claimed = new ClaimedDispatchJob
        {
            Job = record,
            Attempt = attempt,
            ClaimToken = ClaimToken,
        };
        MockStore
            .Setup(x => x.ClaimAsync(It.IsAny<DispatchJobClaim>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([claimed])
            .Verifiable();
    }

    private void SetupUnprotect()
    {
        var kind = KindRegistry.GetKind(typeof(SampleJob));
        var payload = kind.Serialize(new SampleJob { Endpoint = Endpoint }, PayloadSerializer);
        MockProtector
            .Setup(x =>
                x.UnprotectAsync(TenantId, JobId, ProtectedPayload, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(payload)
            .Verifiable();
    }

    private void SetupUnprotectFailure(Exception exception) =>
        MockProtector
            .Setup(x =>
                x.UnprotectAsync(TenantId, JobId, ProtectedPayload, It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(exception)
            .Verifiable();

    private List<DispatchJobFailure> SetupRetry()
    {
        var failures = new List<DispatchJobFailure>();
        MockStore
            .Setup(x =>
                x.RetryAsync(
                    JobId,
                    ClaimToken,
                    It.IsAny<TimeSpan>(),
                    It.IsAny<DispatchJobFailure>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Guid, Guid, TimeSpan, DispatchJobFailure, CancellationToken>(
                (_, _, delay, failure, _) =>
                {
                    Delays.Add(delay);
                    failures.Add(failure);
                }
            )
            .ReturnsAsync(true)
            .Verifiable();
        return failures;
    }

    private List<DispatchJobFailure> SetupPark()
    {
        var failures = new List<DispatchJobFailure>();
        MockStore
            .Setup(x =>
                x.ParkAsync(
                    JobId,
                    ClaimToken,
                    It.IsAny<DispatchJobFailure>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Guid, Guid, DispatchJobFailure, CancellationToken>(
                (_, _, failure, _) => failures.Add(failure)
            )
            .ReturnsAsync(true)
            .Verifiable();
        return failures;
    }

    private void AssertLogged(int eventId, LogLevel level)
    {
        var records = Logger.Collector.GetSnapshot();
        Assert.Contains(records, record => record.Id.Id == eventId && record.Level == level);
    }

    private static TaskCompletionSource<(TimerCallback, object?)> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    #region DrainOnceAsync Tests

    [Fact]
    public async Task DrainOnceAsync_WhenTheJobSucceeds_CompletesIt()
    {
        SetupUnitsOfWork(2);
        SetupClaim(attempt: 1);
        SetupUnprotect();
        MockStore
            .Setup(x => x.CompleteAsync(JobId, ClaimToken, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true)
            .Verifiable();
        var drainer = CreateDrainer();

        var count = await drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Equal(1, count);
        var context = Assert.Single(Runner.Contexts);
        Assert.Equal(JobId, context.DispatchId);
        Assert.Equal(1, context.Attempt);
        Assert.Equal(3, context.MaxAttempts);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenTheJobFailsWithAttemptsLeft_RetriesItWithinTheBackoff()
    {
        var options = new DispatchOptions { MaxAttempts = 3 };
        SetupUnitsOfWork(2);
        SetupClaim(attempt: 1, options);
        SetupUnprotect();
        Runner.Failure = new InvalidOperationException("boom");
        var failures = SetupRetry();
        var drainer = CreateDrainer();

        await drainer.DrainOnceAsync(CancellationToken.None);

        var ceiling = DispatchBackoff.ComputeCeiling(options, 1);
        var delay = Assert.Single(Delays);
        Assert.InRange(delay, TimeSpan.Zero, ceiling);
        var failure = Assert.Single(failures);
        Assert.Equal(typeof(InvalidOperationException).FullName, failure.ExceptionType);
        Assert.Equal(EventIds.OutboxJobFailed, failure.EventId);
        AssertLogged(EventIds.OutboxJobFailed, LogLevel.Warning);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenTheLastAttemptFails_ParksIt()
    {
        SetupUnitsOfWork(2);
        SetupClaim(attempt: 3);
        SetupUnprotect();
        Runner.Failure = new InvalidOperationException("boom");
        var failures = SetupPark();
        var drainer = CreateDrainer();

        await drainer.DrainOnceAsync(CancellationToken.None);

        var failure = Assert.Single(failures);
        Assert.Equal(EventIds.OutboxJobParked, failure.EventId);
        AssertLogged(EventIds.OutboxJobParked, LogLevel.Error);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenThePayloadDoesNotDecrypt_ParksItWithoutRunningIt()
    {
        SetupUnitsOfWork(2);
        SetupClaim(attempt: 1);
        SetupUnprotectFailure(new CryptographicException("bad key"));
        var failures = SetupPark();
        var drainer = CreateDrainer();

        await drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Empty(Runner.Contexts);
        var failure = Assert.Single(failures);
        Assert.Equal(typeof(CryptographicException).FullName, failure.ExceptionType);
        Assert.Equal(EventIds.OutboxJobPayloadUnreadable, failure.EventId);
        AssertLogged(EventIds.OutboxJobPayloadUnreadable, LogLevel.Error);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenTheClaimIsPastItsLastAttempt_ParksItWithoutRunningIt()
    {
        SetupUnitsOfWork(2);
        SetupClaim(attempt: 4);
        var failures = SetupPark();
        var drainer = CreateDrainer();

        await drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Empty(Runner.Contexts);
        var failure = Assert.Single(failures);
        Assert.Equal(EventIds.OutboxJobParked, failure.EventId);
        AssertLogged(EventIds.OutboxJobParked, LogLevel.Error);
    }

    [Fact]
    public async Task DrainOnceAsync_Always_ClaimsOnlyRegisteredKinds()
    {
        SetupUnitsOfWork(1);
        DispatchJobClaim? claim = null;
        MockStore
            .Setup(x => x.ClaimAsync(It.IsAny<DispatchJobClaim>(), It.IsAny<CancellationToken>()))
            .Callback<DispatchJobClaim, CancellationToken>((c, _) => claim = c)
            .ReturnsAsync([])
            .Verifiable();
        var drainer = CreateDrainer();

        var count = await drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Equal(0, count);
        Assert.NotNull(claim);
        Assert.Equal([KindName], claim.Kinds);
        Assert.Equal(Options.MaxConcurrentJobs, claim.Limit);
        Assert.Equal(Options.ClaimDuration, claim.Duration);
        Assert.InRange(claim.Owner.Length, 1, DispatchJobClaim.MaxOwnerLength);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenTheRunnerRunsNoKind_ClaimsNothing()
    {
        Runner.RunsTheKind = false;
        var drainer = CreateDrainer();

        var count = await drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Equal(0, count);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenNoKindIsRegistered_ClaimsNothing()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddPersistedPayloadSerializer();
        serviceCollection.AddDispatchServices();
        await using var emptyProvider = serviceCollection.BuildServiceProvider();
        var emptyRegistry = emptyProvider.GetRequiredService<IDispatchJobKindRegistry>();
        var drainer = CreateDrainer(emptyRegistry, Time);

        var count = await drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Equal(0, count);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenTheHostStopsAsTheJobEnds_CompletesItOnItsOwnToken()
    {
        using var stoppingSource = new CancellationTokenSource();
        Runner.OnRun = stoppingSource.Cancel;
        SetupUnitsOfWork(2);
        SetupClaim(attempt: 1);
        SetupUnprotect();
        var cancelled = true;
        MockStore
            .Setup(x => x.CompleteAsync(JobId, ClaimToken, It.IsAny<CancellationToken>()))
            .Callback<Guid, Guid, CancellationToken>(
                (_, _, token) => cancelled = token.IsCancellationRequested
            )
            .ReturnsAsync(true)
            .Verifiable();
        var drainer = CreateDrainer();

        await drainer.DrainOnceAsync(stoppingSource.Token);

        Assert.True(stoppingSource.IsCancellationRequested);
        Assert.False(cancelled);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenUnprotectingFailsOtherwise_RetriesItWithoutRunningIt()
    {
        SetupUnitsOfWork(2);
        SetupClaim(attempt: 1);
        SetupUnprotectFailure(new HttpRequestException("unreachable"));
        var failures = SetupRetry();
        var drainer = CreateDrainer();

        await drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Empty(Runner.Contexts);
        var failure = Assert.Single(failures);
        Assert.Equal(typeof(HttpRequestException).FullName, failure.ExceptionType);
        Assert.Equal(EventIds.OutboxJobFailed, failure.EventId);
        AssertLogged(EventIds.OutboxJobFailed, LogLevel.Warning);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenTheOutcomeIsNotRecorded_LogsItAndEndsThePass()
    {
        SetupUnitsOfWork(2);
        SetupClaim(attempt: 1);
        SetupUnprotect();
        MockStore
            .Setup(x => x.CompleteAsync(JobId, ClaimToken, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database down"))
            .Verifiable();
        var drainer = CreateDrainer();

        var count = await drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Equal(1, count);
        AssertLogged(EventIds.OutboxJobOutcomeNotRecorded, LogLevel.Warning);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenTheClaimWasTakenAgain_LogsTheLostClaim()
    {
        SetupUnitsOfWork(2);
        SetupClaim(attempt: 1);
        SetupUnprotect();
        MockStore
            .Setup(x => x.CompleteAsync(JobId, ClaimToken, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false)
            .Verifiable();
        var drainer = CreateDrainer();

        await drainer.DrainOnceAsync(CancellationToken.None);

        AssertLogged(EventIds.OutboxJobClaimLost, LogLevel.Debug);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenTheTokenIsCancelled_ClaimsNothing()
    {
        using var stoppingSource = new CancellationTokenSource();
        await stoppingSource.CancelAsync();
        var drainer = CreateDrainer();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await drainer.DrainOnceAsync(stoppingSource.Token)
        );
    }

    #endregion

    #region ExecuteAsync Tests

    [Fact]
    public async Task ExecuteAsync_WhenNotEnabled_ClaimsNothing()
    {
        Options.Enabled = false;
        using var drainer = CreateDrainer();

        await drainer.StartAsync(CancellationToken.None);
        await drainer.StopAsync(CancellationToken.None);

        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    [Fact]
    public async Task ExecuteAsync_WhenAPassFails_DrainsAgainAfterThePollInterval()
    {
        var firstTimer = NewSignal();
        var secondTimer = NewSignal();
        var timers = new List<TaskCompletionSource<(TimerCallback, object?)>>
        {
            firstTimer,
            secondTimer,
        };
        var created = 0;
        var mockTimer = CreateStrictMock<ITimer>();
        // The mock stands for the synchronous Dispose() the code under test calls (ADR-1555).
#pragma warning disable NCID0007
        mockTimer.Setup(x => x.Dispose()).Verifiable();
#pragma warning restore NCID0007
        var mockTimeProvider = CreateStrictMock<TimeProvider>();
        mockTimeProvider
            .Setup(x =>
                x.CreateTimer(
                    It.IsAny<TimerCallback>(),
                    It.IsAny<object?>(),
                    PollInterval,
                    Timeout.InfiniteTimeSpan
                )
            )
            .Callback(
                (TimerCallback callback, object? state, TimeSpan _, TimeSpan _) =>
                    timers[created++].SetResult((callback, state))
            )
            .Returns(mockTimer.Object)
            .Verifiable(Times.Exactly(2));
        SetupUnitsOfWork(2);
        var claims = 0;
        MockStore
            .Setup(x => x.ClaimAsync(It.IsAny<DispatchJobClaim>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
                ++claims == 1
                    ? ValueTask.FromException<IReadOnlyList<ClaimedDispatchJob>>(
                        new InvalidOperationException("unreachable")
                    )
                    : new ValueTask<IReadOnlyList<ClaimedDispatchJob>>([])
            )
            .Verifiable(Times.Exactly(2));
        using var drainer = CreateDrainer(KindRegistry, mockTimeProvider.Object);

        await drainer.StartAsync(CancellationToken.None);
        var (tick, state) = await firstTimer.Task.WaitAsync(WaitTimeout);
        tick(state);
        await secondTimer.Task.WaitAsync(WaitTimeout);
        await drainer.StopAsync(CancellationToken.None);

        Assert.NotNull(drainer.ExecuteTask);
        Assert.True(drainer.ExecuteTask.IsCompletedSuccessfully);
        AssertLogged(EventIds.OutboxDrainFailed, LogLevel.Error);
    }

    [Fact]
    public async Task ExecuteAsync_WhenStoppedDuringThePollWait_StopsWithoutAFailure()
    {
        var timerCreated = NewSignal();
        var mockTimer = CreateStrictMock<ITimer>();
        // The mock stands for the synchronous Dispose() the code under test calls (ADR-1555).
#pragma warning disable NCID0007
        mockTimer.Setup(x => x.Dispose()).Verifiable();
#pragma warning restore NCID0007
        var mockTimeProvider = CreateStrictMock<TimeProvider>();
        mockTimeProvider
            .Setup(x =>
                x.CreateTimer(
                    It.IsAny<TimerCallback>(),
                    It.IsAny<object?>(),
                    PollInterval,
                    Timeout.InfiniteTimeSpan
                )
            )
            .Callback(
                (TimerCallback callback, object? state, TimeSpan _, TimeSpan _) =>
                    timerCreated.SetResult((callback, state))
            )
            .Returns(mockTimer.Object)
            .Verifiable(Times.Once);
        SetupUnitsOfWork(1);
        MockStore
            .Setup(x => x.ClaimAsync(It.IsAny<DispatchJobClaim>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([])
            .Verifiable(Times.Once);
        using var drainer = CreateDrainer(KindRegistry, mockTimeProvider.Object);

        await drainer.StartAsync(CancellationToken.None);
        await timerCreated.Task.WaitAsync(WaitTimeout);
        await drainer.StopAsync(CancellationToken.None);

        Assert.NotNull(drainer.ExecuteTask);
        Assert.True(drainer.ExecuteTask.IsCompletedSuccessfully);
        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    #endregion
}
