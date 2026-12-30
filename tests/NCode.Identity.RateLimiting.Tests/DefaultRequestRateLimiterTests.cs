// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.RateLimiting.Logging;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class DefaultRequestRateLimiterTests : BaseTests, IAsyncLifetime
{
    private const string Cluster = "test";

    private const string ScopeName = "scope-1";

    private const string Surface = "surface";

    private const string Stage = "test";

    private const string PartitionValue = "value";

    // The meter, instrument, unit and attributes of the metric, as dashboards query them.
    private const string MeterName = "NCode.Identity.RateLimiting";

    private const string RequestsName = "ncode.identity.rate_limiting.requests";

    private const string RequestsUnit = "{request}";

    private const string PartitionAttribute = "ncode.identity.rate_limiting.partition";

    private const string ResultAttribute = "ncode.identity.rate_limiting.result";

    // Fifteen seconds into the minute, so the previous window weighs three quarters.
    private static DateTimeOffset WindowStart { get; } = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset Now { get; } = WindowStart.AddSeconds(15);

    // The one-day window that contains Now starts at midnight UTC.
    private static DateTimeOffset DayStart { get; } = new(2026, 10, 19, 0, 0, 0, TimeSpan.Zero);

    private Mock<IRateLimitDescriptorCatalog> MockCatalog { get; }

    private Mock<ICounterService> MockCounterService { get; }

    private ServiceProvider CoordinationServices { get; }

    private ICounterService SharedCounterService { get; }

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private FakeLogCollector LogCollector { get; } = new();

    private RateLimitJudgementMetrics Metrics { get; }

    private MetricCollector<long> Collector { get; }

    private RecordingRateLimitScope Scope { get; }

    private RateLimitContext Context { get; } =
        new() { HttpContext = new DefaultHttpContext(), Surface = Surface };

    private DefaultRequestRateLimiter Limiter { get; }

    private List<(string Name, string? Result)> Judgements =>
        Scope
            .Observed.SelectMany(observed => observed.Judgements)
            .Select(judgement => (judgement.Descriptor.Name, judgement.Result))
            .ToList();

    private List<(int EventId, LogLevel Level)> LogEntries =>
        LogCollector.GetSnapshot().Select(record => (record.Id.Id, record.Level)).ToList();

    public DefaultRequestRateLimiterTests()
    {
        MockCatalog = CreateStrictMock<IRateLimitDescriptorCatalog>();
        MockCounterService = CreateStrictMock<ICounterService>();
        CoordinationServices = CreateCoordinationServices(TimeProvider);
        SharedCounterService = CoordinationServices.GetRequiredService<ICounterService>();
        var meterFactory = CoordinationServices.GetRequiredService<IMeterFactory>();
        Metrics = new RateLimitJudgementMetrics(meterFactory);
        Collector = new MetricCollector<long>(meterFactory, MeterName, RequestsName);
        var keyspace = new Keyspace(Cluster, ScopeName);
        Scope = new RecordingRateLimitScope(keyspace);
        Limiter = CreateLimiter(MockCounterService.Object);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await CoordinationServices.DisposeAsync();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Collector.Dispose();

        base.Dispose(disposing);
    }

    #region Scaffolding

    // The in-process provider's counters, which several limiters share as the nodes of one deployment share a networked
    // provider's.
    private static ServiceProvider CreateCoordinationServices(TimeProvider timeProvider)
    {
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton(timeProvider);
        serviceCollection.AddLogging();
        serviceCollection.AddMetrics();
        serviceCollection.AddCoordination(builder =>
            builder.AddInProcessProvider().UseSingleNode().Bind(binding)
        );
        var options = new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true };
        return serviceCollection.BuildServiceProvider(options);
    }

    private DefaultRequestRateLimiter CreateLimiter(ICounterService counterService)
    {
        var logger = new FakeLogger<DefaultRequestRateLimiter>(LogCollector);
        return new DefaultRequestRateLimiter(
            MockCatalog.Object,
            counterService,
            TimeProvider,
            Metrics,
            logger
        );
    }

    private void SetupStage(params RateLimitDescriptor[] descriptors)
    {
        ImmutableArray<RateLimitDescriptor> stage = [.. descriptors];
        MockCatalog.Setup(x => x.GetStage(Surface, Stage)).Returns(stage).Verifiable();
    }

    private void SetupPrevious(string name, long count, DateTimeOffset? windowStart = null)
    {
        var previousStart = (windowStart ?? WindowStart).AddMinutes(-1);
        var previousKey = CreateKey(name, previousStart);
        MockCounterService
            .Setup(x => x.ReadAsync(previousKey, null, CancellationToken.None))
            .ReturnsAsync(count)
            .Verifiable();
    }

    private void SetupIncrements(
        IReadOnlyList<CounterIncrement> expected,
        int? exceededIndex,
        params long[] counts
    )
    {
        var result = new CounterBatchResult(counts) { ExceededIndex = exceededIndex };
        MockCounterService
            .Setup(x =>
                x.IncrementBatchAsync(
                    It.Is<IReadOnlyList<CounterIncrement>>(actual => IsSameBatch(actual, expected)),
                    null,
                    CancellationToken.None
                )
            )
            .ReturnsAsync(result)
            .Verifiable();
    }

    private static bool IsSameBatch(
        IReadOnlyList<CounterIncrement> actual,
        IReadOnlyList<CounterIncrement> expected
    ) =>
        actual.Count == expected.Count
        && actual
            .Zip(expected)
            .All(pair =>
                pair.First.Key == pair.Second.Key
                && pair.First.Amount == pair.Second.Amount
                && pair.First.Limit == pair.Second.Limit
                && pair.First.TimeToLive == pair.Second.TimeToLive
            );

    private RateLimitDescriptor CreateDescriptor(
        string name,
        int? limit,
        int order = 0,
        Func<RateLimitContext, string?>? selector = null
    )
    {
        if (limit is { } value)
            Scope.Allowances[name] = new RateLimitAllowance(value, 0);

        return new RateLimitDescriptor
        {
            Name = name,
            Surfaces = [Surface],
            Stage = Stage,
            Order = order,
            Window = TimeSpan.FromMinutes(1),
            IsSliding = true,
            PartitionValueSelector = selector ?? (static _ => PartitionValue),
        };
    }

    // A sliding increment fifteen seconds into the window that starts at windowStart (WindowStart by default).
    private static CounterIncrement CreateSlidingIncrement(
        string name,
        long bound,
        DateTimeOffset? windowStart = null
    )
    {
        var start = windowStart ?? WindowStart;
        var key = CreateKey(name, start);
        var window = TimeSpan.FromSeconds(105);
        var ttl = new TimeToLive(window);
        return new CounterIncrement(key, 1, bound, ttl);
    }

    private RateLimitDescriptor CreateFixedDescriptor(string name, int limit, int overage)
    {
        Scope.Allowances[name] = new RateLimitAllowance(limit, overage);
        return new RateLimitDescriptor
        {
            Name = name,
            Surfaces = [Surface],
            Stage = Stage,
            Window = TimeSpan.FromDays(1),
            IsSliding = false,
            PartitionValueSelector = static _ => PartitionValue,
        };
    }

    private static CounterIncrement CreateFixedIncrement(string name, long bound)
    {
        var key = CreateKey(name, DayStart);
        var window = new TimeSpan(11, 59, 45);
        var ttl = new TimeToLive(window);
        return new CounterIncrement(key, 1, bound, ttl);
    }

    private static CoordinationKey CreateKey(string partition, DateTimeOffset windowStart)
    {
        var keyspace = new Keyspace(Cluster, ScopeName);
        var ticks = windowStart.UtcTicks.ToString(CultureInfo.InvariantCulture);
        return CoordinationKeys.Create(keyspace, "rate-limit", partition, PartitionValue, ticks);
    }

    private List<string> SetupManyLimits(int count)
    {
        var descriptors = Enumerable
            .Range(0, count)
            .Select(i => CreateDescriptor($"limit{i:D2}", limit: 10, order: i))
            .ToArray();
        SetupStage(descriptors);
        foreach (var descriptor in descriptors)
            SetupPrevious(descriptor.Name, 0);

        return [.. descriptors.Select(descriptor => descriptor.Name)];
    }

    private void SetupLimitedStage()
    {
        var descriptor = CreateDescriptor("limited", limit: 1);
        SetupStage(descriptor);
    }

    #endregion

    #region AcquireAsync Tests

    [Fact]
    public async Task AcquireAsync_WhenTheScopeGivesNoAllowance_AdmitsAndObservesTheDescriptorWithoutTheStore()
    {
        var descriptor = CreateDescriptor("unlimited", limit: null);
        SetupStage(descriptor);

        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        var observed = Assert.Single(Scope.Observed);
        var judgement = Assert.Single(observed.Judgements);
        Assert.False(decision.IsRejected);
        Assert.Equal(Stage, observed.Stage);
        Assert.Equal(decision, observed.Decision);
        Assert.Same(descriptor, judgement.Descriptor);
        Assert.Equal(PartitionValue, judgement.PartitionValue);
        Assert.Null(judgement.Allowance);
        Assert.Null(judgement.Result);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheEstimateIsWithinTheLimit_AdmitsInOneBatch()
    {
        var descriptor = CreateDescriptor("within", limit: 10);
        SetupStage(descriptor);
        SetupPrevious("within", 4);
        var increment = CreateSlidingIncrement("within", bound: 7);
        SetupIncrements([increment], null, 7);

        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        var observed = Assert.Single(Scope.Observed);
        Assert.False(decision.IsRejected);
        Assert.Equal(decision, observed.Decision);
        Assert.Equal([("within", RateLimitResults.Admitted)], Judgements);
        Assert.Empty(LogEntries);
    }

    [Fact]
    public async Task AcquireAsync_WhenThePreviousWindowPushesTheEstimateOverTheLimit_RejectsUntilTheEstimateAdmitsAnother()
    {
        var descriptor = CreateDescriptor("crowded", limit: 10);
        SetupStage(descriptor);
        SetupPrevious("crowded", 12);
        var increment = CreateSlidingIncrement("crowded", bound: 1);
        SetupIncrements([increment], 0, 3);

        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        var observed = Assert.Single(Scope.Observed);
        Assert.True(decision.IsRejected);
        Assert.Equal(TimeSpan.FromSeconds(15), decision.RetryAfter);
        Assert.Equal(decision, observed.Decision);
        Assert.Equal([("crowded", RateLimitResults.Rejected)], Judgements);
        Assert.Empty(LogEntries);
    }

    [Theory]
    [InlineData(16, new[] { 16 })]
    [InlineData(17, new[] { 16, 1 })]
    [InlineData(32, new[] { 16, 16 })]
    public async Task AcquireAsync_WhenTheLimitsExceedOneBatch_IncrementsThemInBatchesOfAtMostTheMaximum(
        int limitCount,
        int[] batchSizes
    )
    {
        var names = SetupManyLimits(limitCount);
        var offset = 0;
        foreach (var size in batchSizes)
        {
            var batch = names
                .Skip(offset)
                .Take(size)
                .Select(name => CreateSlidingIncrement(name, bound: 10))
                .ToList();
            var counts = Enumerable.Repeat(1L, size).ToArray();
            SetupIncrements(batch, null, counts);
            offset += size;
        }

        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.False(decision.IsRejected);
        Assert.Equal(limitCount, Judgements.Count);
        Assert.All(
            Judgements,
            judgement => Assert.Equal(RateLimitResults.Admitted, judgement.Result)
        );
    }

    [Fact]
    public async Task AcquireAsync_WhenALimitInTheFirstBatchRejects_DoesNotIncrementTheLaterBatches()
    {
        var names = SetupManyLimits(32);
        var batch = names.Take(16).Select(name => CreateSlidingIncrement(name, bound: 10)).ToList();
        SetupIncrements(batch, 3, [1L, 1L, 1L, 11L]);

        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        var judged = Judgements.Where(judgement => judgement.Result is not null);
        Assert.True(decision.IsRejected);
        Assert.Equal(
            [
                (names[0], RateLimitResults.Admitted),
                (names[1], RateLimitResults.Admitted),
                (names[2], RateLimitResults.Admitted),
                (names[3], RateLimitResults.Rejected),
            ],
            judged
        );
    }

    [Fact]
    public async Task AcquireAsync_WhenAnEarlierLimitRejects_StopsTheBatchThere()
    {
        var first = CreateDescriptor("first", limit: 10, order: 100);
        var second = CreateDescriptor("second", limit: 20, order: 200);
        SetupStage(first, second);
        SetupPrevious("first", 0);
        SetupPrevious("second", 0);
        var firstIncrement = CreateSlidingIncrement("first", bound: 10);
        var secondIncrement = CreateSlidingIncrement("second", bound: 20);
        SetupIncrements([firstIncrement, secondIncrement], 0, 11);

        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.True(decision.IsRejected);
        Assert.Equal([("first", RateLimitResults.Rejected), ("second", null)], Judgements);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheSelectorReturnsNull_SkipsTheDescriptor()
    {
        var skipped = CreateDescriptor(
            "skipped",
            limit: 10,
            order: 100,
            selector: static _ => null
        );
        var applied = CreateDescriptor("applied", limit: 10, order: 200);
        SetupStage(skipped, applied);
        SetupPrevious("applied", 0);
        var increment = CreateSlidingIncrement("applied", bound: 10);
        SetupIncrements([increment], null, 1);

        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.False(decision.IsRejected);
        Assert.Equal([("applied", RateLimitResults.Admitted)], Judgements);
    }

    [Fact]
    public async Task AcquireAsync_WhenAFixedWindowIsWithinItsLimit_Admits()
    {
        var descriptor = CreateFixedDescriptor("daily", limit: 5, overage: 0);
        SetupStage(descriptor);
        var increment = CreateFixedIncrement("daily", bound: 5);
        SetupIncrements([increment], null, 5);

        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.False(decision.IsRejected);
        Assert.Equal([("daily", RateLimitResults.Admitted)], Judgements);
        Assert.Empty(LogEntries);
    }

    [Fact]
    public async Task AcquireAsync_WhenAFixedWindowIsPastItsLimitWithinTheOverage_AdmitsAsOverage()
    {
        var descriptor = CreateFixedDescriptor("daily", limit: 5, overage: 2);
        SetupStage(descriptor);
        var increment = CreateFixedIncrement("daily", bound: 7);
        SetupIncrements([increment], null, 6);

        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.False(decision.IsRejected);
        Assert.Equal([("daily", RateLimitResults.Overage)], Judgements);
        Assert.Empty(LogEntries);
    }

    [Fact]
    public async Task AcquireAsync_WhenAFixedWindowIsPastItsLimitAndOverage_RejectsUntilTheWindowEnds()
    {
        var descriptor = CreateFixedDescriptor("daily", limit: 5, overage: 2);
        SetupStage(descriptor);
        var increment = CreateFixedIncrement("daily", bound: 7);
        SetupIncrements([increment], 0, 8);

        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.True(decision.IsRejected);
        Assert.Equal(new TimeSpan(11, 59, 45), decision.RetryAfter);
        Assert.Equal([("daily", RateLimitResults.Rejected)], Judgements);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheStoreThrows_AdmitsEveryLimitUncountedAndLogsAWarning()
    {
        SetupLimitedStage();
        MockCounterService
            .Setup(x => x.ReadAsync(It.IsAny<CoordinationKey>(), null, CancellationToken.None))
            .ThrowsAsync(new InvalidOperationException("The store is unavailable."))
            .Verifiable();

        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.False(decision.IsRejected);
        Assert.Equal([("limited", RateLimitResults.StoreUnavailable)], Judgements);
        Assert.Equal([(EventIds.RateLimitStoreUnavailable, LogLevel.Warning)], LogEntries);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheStoreThrewWithinTheRetryInterval_AdmitsWithoutCallingIt()
    {
        SetupLimitedStage();
        MockCounterService
            .Setup(x => x.ReadAsync(It.IsAny<CoordinationKey>(), null, CancellationToken.None))
            .ThrowsAsync(new InvalidOperationException("The store is unavailable."))
            .Verifiable(Times.Once);

        await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);
        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.False(decision.IsRejected);
        Assert.Equal(
            [
                ("limited", RateLimitResults.StoreUnavailable),
                ("limited", RateLimitResults.StoreUnavailable),
            ],
            Judgements
        );
        Assert.Equal([(EventIds.RateLimitStoreUnavailable, LogLevel.Warning)], LogEntries);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheStoreAnswersAfterTheRetryInterval_EnforcesAndLogsTheRecovery()
    {
        SetupLimitedStage();
        // The first call fails 50 seconds after Now; the retry interval then ends fifteen seconds into the next window.
        var failureDelay = TimeSpan.FromSeconds(50);
        TimeProvider.Advance(failureDelay);
        var nextWindowStart = WindowStart.AddMinutes(1);
        var previousKey = CreateKey("limited", WindowStart);
        var reads = 0;
        MockCounterService
            .Setup(x => x.ReadAsync(previousKey, null, CancellationToken.None))
            .Returns(() =>
            {
                reads++;
                return reads == 1
                    ? ValueTask.FromException<long>(
                        new InvalidOperationException("The store is unavailable.")
                    )
                    : ValueTask.FromResult(0L);
            })
            .Verifiable(Times.Exactly(2));
        var increment = CreateSlidingIncrement("limited", 1, nextWindowStart);
        SetupIncrements([increment], 0, 2);

        await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);
        TimeProvider.Advance(DefaultRequestRateLimiter.StoreRetryInterval);
        var decision = await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.True(decision.IsRejected);
        Assert.Equal(
            [
                ("limited", RateLimitResults.StoreUnavailable),
                ("limited", RateLimitResults.Rejected),
            ],
            Judgements
        );
        Assert.Equal(
            [
                (EventIds.RateLimitStoreUnavailable, LogLevel.Warning),
                (EventIds.RateLimitStoreRecovered, LogLevel.Information),
            ],
            LogEntries
        );
    }

    [Fact]
    public async Task AcquireAsync_WhenTheStoreDoesNotAnswerInTime_Admits()
    {
        SetupLimitedStage();
        var unanswered = new TaskCompletionSource<long>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var pendingRead = new ValueTask<long>(unanswered.Task);
        MockCounterService
            .Setup(x => x.ReadAsync(It.IsAny<CoordinationKey>(), null, CancellationToken.None))
            .Returns(pendingRead)
            .Verifiable();

        var pending = Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);
        var tick = TimeSpan.FromTicks(1);
        TimeProvider.Advance(DefaultRequestRateLimiter.StoreTimeout - tick);
        Assert.False(pending.IsCompleted);
        TimeProvider.Advance(tick);
        var pendingTask = pending.AsTask();
        var waitLimit = TimeSpan.FromSeconds(10);
        var decision = await pendingTask.WaitAsync(waitLimit);

        // The abandoned call's eventual failure is observed rather than left unobserved.
        unanswered.SetException(new TimeoutException("The store timed out."));

        Assert.False(decision.IsRejected);
        Assert.Equal([("limited", RateLimitResults.StoreUnavailable)], Judgements);
        Assert.Equal([(EventIds.RateLimitStoreUnavailable, LogLevel.Warning)], LogEntries);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheStoreCallIsCancelled_Throws()
    {
        using var cancellationSource = new CancellationTokenSource();
        await cancellationSource.CancelAsync();
        SetupLimitedStage();
        MockCounterService
            .Setup(x => x.ReadAsync(It.IsAny<CoordinationKey>(), null, cancellationSource.Token))
            .ThrowsAsync(new OperationCanceledException(cancellationSource.Token))
            .Verifiable();

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await Limiter.AcquireAsync(Stage, Context, Scope, cancellationSource.Token)
        );

        // A cancelled call is not a store failure: it opens no breaker and judges nothing.
        Assert.Empty(Scope.Observed);
        Assert.Empty(LogEntries);
    }

    #endregion

    #region Shared Store Tests

    [Fact]
    public async Task AcquireAsync_WhenRequestsAreSpreadAcrossNodes_EnforcesOneSlidingLimit()
    {
        SetupLimitedStage();
        var nodeOne = CreateLimiter(SharedCounterService);
        var nodeTwo = CreateLimiter(SharedCounterService);

        var first = await nodeOne.AcquireAsync(Stage, Context, Scope, CancellationToken.None);
        var second = await nodeTwo.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.False(first.IsRejected);
        Assert.True(second.IsRejected);
        Assert.Equal(
            [("limited", RateLimitResults.Admitted), ("limited", RateLimitResults.Rejected)],
            Judgements
        );
    }

    [Fact]
    public async Task AcquireAsync_WhenTheNextWindowBegins_WeighsThePreviousWindowCountedOnAnotherNode()
    {
        var descriptor = CreateDescriptor("sliding", limit: 2);
        SetupStage(descriptor);
        var nodeOne = CreateLimiter(SharedCounterService);
        var nodeTwo = CreateLimiter(SharedCounterService);

        await nodeOne.AcquireAsync(Stage, Context, Scope, CancellationToken.None);
        await nodeOne.AcquireAsync(Stage, Context, Scope, CancellationToken.None);
        var interval = TimeSpan.FromMinutes(1);
        TimeProvider.Advance(interval);
        var decision = await nodeTwo.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.True(decision.IsRejected);
    }

    [Fact]
    public async Task AcquireAsync_WhenADailyQuotaIsSpreadAcrossNodes_CountsItsLimitAndOverageOnce()
    {
        var descriptor = CreateFixedDescriptor("daily", limit: 1, overage: 1);
        SetupStage(descriptor);
        var nodeOne = CreateLimiter(SharedCounterService);
        var nodeTwo = CreateLimiter(SharedCounterService);

        await nodeOne.AcquireAsync(Stage, Context, Scope, CancellationToken.None);
        await nodeTwo.AcquireAsync(Stage, Context, Scope, CancellationToken.None);
        var third = await nodeOne.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.True(third.IsRejected);
        Assert.Equal(
            [
                ("daily", RateLimitResults.Admitted),
                ("daily", RateLimitResults.Overage),
                ("daily", RateLimitResults.Rejected),
            ],
            Judgements
        );
    }

    [Fact]
    public async Task AcquireAsync_WhenALimitIsJudged_CountsItByItsNameAndResultWithTheScopesAttributes()
    {
        var descriptor = CreateDescriptor("within", limit: 10);
        SetupStage(descriptor);
        SetupPrevious("within", 4);
        var increment = CreateSlidingIncrement("within", bound: 7);
        SetupIncrements([increment], null, 7);
        Scope.MeasurementTags = new TagList { { "scope.attribute", "value" } };

        await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        var measurement = Assert.Single(Collector.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(RequestsUnit, Collector.Instrument?.Unit);
        Assert.Equal("within", measurement.Tags[PartitionAttribute]);
        Assert.Equal(RateLimitResults.Admitted, measurement.Tags[ResultAttribute]);
        Assert.Equal("value", measurement.Tags["scope.attribute"]);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheStoreThrows_CountsEachLimitAsStoreUnavailable()
    {
        SetupLimitedStage();
        MockCounterService
            .Setup(x => x.ReadAsync(It.IsAny<CoordinationKey>(), null, CancellationToken.None))
            .ThrowsAsync(new InvalidOperationException("The store is unavailable."))
            .Verifiable();

        await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        var measurement = Assert.Single(Collector.GetMeasurementSnapshot());
        Assert.Equal("limited", measurement.Tags[PartitionAttribute]);
        Assert.Equal(RateLimitResults.StoreUnavailable, measurement.Tags[ResultAttribute]);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheScopeGivesNoAllowance_CountsNothing()
    {
        var descriptor = CreateDescriptor("unlimited", limit: null);
        SetupStage(descriptor);

        await Limiter.AcquireAsync(Stage, Context, Scope, CancellationToken.None);

        Assert.Empty(Collector.GetMeasurementSnapshot());
    }

    #endregion

    /// <summary>
    /// A <see cref="RateLimitScope"/> that gives the allowances a test sets and records each stage it observes.
    /// </summary>
    /// <param name="keyspace">The keyspace the request's counters lie in.</param>
    private sealed class RecordingRateLimitScope(Keyspace keyspace) : RateLimitScope
    {
        public Dictionary<string, RateLimitAllowance> Allowances { get; } = [];

        public TagList MeasurementTags { get; set; }

        public List<(
            string Stage,
            RateLimitJudgement[] Judgements,
            RateLimitDecision Decision
        )> Observed { get; } = [];

        public override Keyspace Keyspace { get; } = keyspace;

        public override RateLimitAllowance? GetAllowance(RateLimitDescriptor descriptor) =>
            Allowances.TryGetValue(descriptor.Name, out var allowance) ? allowance : null;

        public override TagList GetMeasurementTags() => MeasurementTags;

        public override void OnJudged(
            string stage,
            IReadOnlyList<RateLimitJudgement> judgements,
            RateLimitDecision decision
        ) => Observed.Add((stage, [.. judgements], decision));
    }
}
