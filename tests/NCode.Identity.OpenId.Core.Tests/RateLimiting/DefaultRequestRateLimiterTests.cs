// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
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
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.RateLimiting;
using NCode.Identity.Settings;
using Xunit;
using RateLimitingEventIds = NCode.Identity.RateLimiting.Logging.EventIds;

namespace NCode.Identity.OpenId.Core.Tests.RateLimiting;

public sealed class DefaultRequestRateLimiterTests : BaseTests, IAsyncLifetime
{
    private const string TenantId = "tenant-1";

    private const string Stage = "test";

    private const string PartitionValue = "value";

    // Fifteen seconds into the minute, so the previous window weighs three quarters.
    private static DateTimeOffset WindowStart { get; } = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset Now { get; } = WindowStart.AddSeconds(15);

    // The one-day window that contains Now starts at midnight UTC.
    private static DateTimeOffset DayStart { get; } = new(2026, 10, 19, 0, 0, 0, TimeSpan.Zero);

    private Mock<IRateLimitDescriptorCatalog> MockCatalog { get; }

    private Mock<ICounterService> MockCounterService { get; }

    private ServiceProvider CoordinationServices { get; }

    private ICounterService SharedCounterService { get; }

    private TenantKeyspaces Keyspaces { get; } = SingleNodeCoordination.CreateTenantKeyspaces();

    private AuthenticationMetrics Metrics { get; }

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private Mock<OpenIdContext> MockContext { get; }

    private Mock<IReadOnlySettingCollection> MockTenantSettings { get; }

    private DefaultHttpContext HttpContext { get; } = new();

    private Dictionary<string, TenantRateLimit> TenantRateLimits { get; } = [];

    // One collector holds both loggers' entries, in the order they were logged.
    private FakeLogCollector LogCollector { get; } = new();

    private DefaultTenantRateLimiter Limiter { get; }

    private ServiceProvider MetricsProvider { get; }

    private MetricCollector<long> Collector { get; }

    private List<(string? Partition, string? Result)> Judgements =>
        Collector
            .GetMeasurementSnapshot()
            .Select(measurement =>
                (
                    measurement.Tags.GetValueOrDefault(
                        AuthenticationMetrics.RateLimitingPartitionAttribute
                    ) as string,
                    measurement.Tags.GetValueOrDefault(
                        AuthenticationMetrics.RateLimitingResultAttribute
                    ) as string
                )
            )
            .ToList();

    private List<(int EventId, LogLevel Level)> LogEntries =>
        LogCollector.GetSnapshot().Select(record => (record.Id.Id, record.Level)).ToList();

    public DefaultRequestRateLimiterTests()
    {
        // The meter factory scopes the meter to this test, so the collector sees only this limiter's measurements.
        MetricsProvider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var meterFactory = MetricsProvider.GetRequiredService<IMeterFactory>();
        Collector = new MetricCollector<long>(
            meterFactory,
            OpenIdAuthenticationMetrics.MeterName,
            AuthenticationMetrics.RateLimitingRequestsName
        );

        MockCatalog = CreateStrictMock<IRateLimitDescriptorCatalog>();
        MockCounterService = CreateStrictMock<ICounterService>();
        CoordinationServices = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
        SharedCounterService = CoordinationServices.GetRequiredService<ICounterService>();
        Metrics = new AuthenticationMetrics(meterFactory);
        MockContext = CreateStrictMock<OpenIdContext>();
        MockTenantSettings = CreateStrictMock<IReadOnlySettingCollection>();
        Limiter = CreateLimiter(MockCounterService.Object);

        // Every judgement reads the request's HTTP context for its rate-limit state and its endpoint.
        MockContext.Setup(x => x.Http).Returns(HttpContext).Verifiable();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Collector.Dispose();
        }

        base.Dispose(disposing);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await CoordinationServices.DisposeAsync();
        await MetricsProvider.DisposeAsync();
    }

    #region Scaffolding

    private void SetupTenant(bool readsSettings = true, bool readsTenantId = true)
    {
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        if (readsTenantId)
            mockTenant.Setup(x => x.TenantId).Returns(TenantId).Verifiable();
        if (readsSettings)
        {
            var mockProvider = CreateStrictMock<IReadOnlySettingCollectionProvider>();
            mockProvider.Setup(x => x.Collection).Returns(MockTenantSettings.Object).Verifiable();
            mockTenant.Setup(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
        }

        MockContext.Setup(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
    }

    private void SetupStage(params RateLimitDescriptor[] descriptors)
    {
        ImmutableArray<RateLimitDescriptor> stage = [.. descriptors];
        MockCatalog
            .Setup(x => x.GetStage(OpenIdRateLimitSurfaces.OpenId, Stage))
            .Returns(stage)
            .Verifiable();
    }

    private static void SetupLimit(
        Mock<IReadOnlySettingCollection> mockSettings,
        SettingKey<int> key,
        int? limit
    )
    {
        var value = limit.GetValueOrDefault();
        mockSettings.Setup(x => x.TryGetValue(key, out value)).Returns(limit.HasValue).Verifiable();
    }

    private static void SetupEnvironmentType(Mock<IReadOnlySettingCollection> mockSettings) =>
        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.EnvironmentType))
            .Returns(OpenIdConstants.TenantEnvironmentTypes.Production)
            .Verifiable();

    // The tenant rate limiter judges through a request rate limiter of its own, as a node of a deployment does.
    private DefaultTenantRateLimiter CreateLimiter(ICounterService counterService)
    {
        var rateLimiterLogger = new FakeLogger<DefaultRequestRateLimiter>(LogCollector);
        var rateLimiter = new DefaultRequestRateLimiter(
            MockCatalog.Object,
            counterService,
            TimeProvider,
            rateLimiterLogger
        );
        var tenantCatalog = new DictionaryTenantRateLimitCatalog(TenantRateLimits);
        var logger = new FakeLogger<DefaultTenantRateLimiter>(LogCollector);
        return new DefaultTenantRateLimiter(rateLimiter, tenantCatalog, Keyspaces, Metrics, logger);
    }

    private void SetupPrevious(string name, long count, DateTimeOffset? windowStart = null)
    {
        var previousStart = (windowStart ?? WindowStart).AddMinutes(-1);
        var previousKey = CreateKey(name, PartitionValue, previousStart);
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

    private static SettingKey<int> GetLimitKey(string name) => new($"{name}_limit");

    private RateLimitDescriptor CreateDescriptor(
        string name,
        int order = 0,
        string? usageMeter = null,
        Func<RateLimitContext, string?>? selector = null
    )
    {
        TenantRateLimits[name] = new TenantRateLimit
        {
            Name = name,
            LimitKey = GetLimitKey(name),
            UsageMeter = usageMeter,
        };
        return new RateLimitDescriptor
        {
            Name = name,
            Surfaces = [OpenIdRateLimitSurfaces.OpenId],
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
        var key = CreateKey(name, PartitionValue, start);
        var window = TimeSpan.FromSeconds(105);
        var ttl = new TimeToLive(window);
        return new CounterIncrement(key, 1, bound, ttl);
    }

    private static SettingKey<int> GetOverageKey(string name) => new($"{name}_overage");

    private RateLimitDescriptor CreateFixedDescriptor(string name)
    {
        TenantRateLimits[name] = new TenantRateLimit
        {
            Name = name,
            LimitKey = GetLimitKey(name),
            OverageKey = GetOverageKey(name),
            UsageMeter = "meter",
            OverageUsageMeter = "meter_overage",
        };
        return new RateLimitDescriptor
        {
            Name = name,
            Surfaces = [OpenIdRateLimitSurfaces.OpenId],
            Stage = Stage,
            Window = TimeSpan.FromDays(1),
            IsSliding = false,
            PartitionValueSelector = static _ => PartitionValue,
        };
    }

    private static CounterIncrement CreateFixedIncrement(string name, long limit)
    {
        var key = CreateKey(name, PartitionValue, DayStart);
        var window = new TimeSpan(11, 59, 45);
        var ttl = new TimeToLive(window);
        return new CounterIncrement(key, 1, limit, ttl);
    }

    private static CoordinationKey CreateKey(
        string partition,
        string value,
        DateTimeOffset windowStart
    )
    {
        var keyspace = new Keyspace(SingleNodeCoordination.Cluster, TenantId);
        var ticks = windowStart.UtcTicks.ToString(CultureInfo.InvariantCulture);
        return CoordinationKeys.Create(keyspace, "rate-limit", partition, value, ticks);
    }

    private List<string> SetupManyLimits(int count)
    {
        var descriptors = Enumerable
            .Range(0, count)
            .Select(i => CreateDescriptor($"limit{i:D2}", order: i))
            .ToArray();
        SetupStage(descriptors);
        SetupTenant();
        foreach (var descriptor in descriptors)
        {
            SetupLimit(MockTenantSettings, GetLimitKey(descriptor.Name), 10);
            SetupPrevious(descriptor.Name, 0);
        }

        SetupEnvironmentType(MockTenantSettings);
        return [.. descriptors.Select(descriptor => descriptor.Name)];
    }

    private RateLimitDescriptor SetupLimitedStage()
    {
        var descriptor = CreateDescriptor("limited", usageMeter: "limited_meter");
        SetupStage(descriptor);
        SetupTenant();
        SetupLimit(MockTenantSettings, GetLimitKey(descriptor.Name), 1);
        SetupEnvironmentType(MockTenantSettings);
        return descriptor;
    }

    #endregion

    #region AcquireAsync Tests

    [Fact]
    public async Task AcquireAsync_WhenNoDescriptorHasALimit_AdmitsAndAddsItsUsageMeterWithoutTheStore()
    {
        var descriptor = CreateDescriptor("unlimited", usageMeter: "unlimited_meter");
        SetupStage(descriptor);
        SetupTenant(readsTenantId: false);
        SetupLimit(MockTenantSettings, GetLimitKey(descriptor.Name), null);

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.False(decision.IsRejected);
        Assert.False(state.IsRefused);
        Assert.Equal(["unlimited_meter"], state.UsageMeters);
        Assert.Empty(Judgements);
    }

    [Fact]
    public async Task AcquireAsync_WhenALimitIsJudged_TagsTheMeasurementWithTheTenantEnvironmentType()
    {
        var descriptor = CreateDescriptor("tagged", usageMeter: "tagged_meter");
        SetupStage(descriptor);
        SetupTenant();
        SetupLimit(MockTenantSettings, GetLimitKey(descriptor.Name), 10);
        SetupEnvironmentType(MockTenantSettings);
        SetupPrevious("tagged", 0);
        var increment = CreateSlidingIncrement("tagged", bound: 10);
        SetupIncrements([increment], null, 1);

        await Limiter.AcquireAsync(Stage, MockContext.Object, null, CancellationToken.None);

        var measurement = Assert.Single(Collector.GetMeasurementSnapshot());
        Assert.Equal(
            OpenIdConstants.TenantEnvironmentTypes.Production,
            measurement.Tags.GetValueOrDefault(AuthenticationMetrics.TenantEnvironmentTypeAttribute)
        );
    }

    [Fact]
    public async Task AcquireAsync_WhenAUsageMeterIsAddedAgain_KeepsItOnce()
    {
        var first = CreateDescriptor("first", order: 100, usageMeter: "shared");
        var second = CreateDescriptor("second", order: 200, usageMeter: "shared");
        SetupStage(first, second);
        SetupTenant(readsTenantId: false);
        SetupLimit(MockTenantSettings, GetLimitKey(first.Name), null);
        SetupLimit(MockTenantSettings, GetLimitKey(second.Name), null);

        var firstDecision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );
        var secondDecision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.False(firstDecision.IsRejected);
        Assert.False(secondDecision.IsRejected);
        Assert.Equal(["shared"], state.UsageMeters);
        Assert.Empty(Judgements);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheEstimateIsWithinTheLimit_AdmitsInOneBatch()
    {
        var descriptor = CreateDescriptor("within", usageMeter: "within_meter");
        SetupStage(descriptor);
        SetupTenant();
        SetupLimit(MockTenantSettings, GetLimitKey(descriptor.Name), 10);
        SetupEnvironmentType(MockTenantSettings);
        SetupPrevious("within", 4);
        var increment = CreateSlidingIncrement("within", bound: 7);
        SetupIncrements([increment], null, 7);

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.False(decision.IsRejected);
        Assert.False(state.IsRefused);
        Assert.Equal(["within_meter"], state.UsageMeters);
        Assert.Equal([("within", RateLimitResults.Admitted)], Judgements);
        Assert.Empty(LogEntries);
    }

    [Fact]
    public async Task AcquireAsync_WhenThePreviousWindowPushesTheEstimateOverTheLimit_RejectsUntilTheEstimateAdmitsAnother()
    {
        var descriptor = CreateDescriptor("crowded", usageMeter: "crowded_meter");
        SetupStage(descriptor);
        SetupTenant();
        SetupLimit(MockTenantSettings, GetLimitKey(descriptor.Name), 10);
        SetupEnvironmentType(MockTenantSettings);
        SetupPrevious("crowded", 12);
        var increment = CreateSlidingIncrement("crowded", bound: 1);
        SetupIncrements([increment], 0, 3);

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.True(decision.IsRejected);
        Assert.Equal(TimeSpan.FromSeconds(15), decision.RetryAfter);
        Assert.True(state.IsRefused);
        Assert.Empty(state.UsageMeters);
        Assert.Equal([("crowded", RateLimitResults.Rejected)], Judgements);
        Assert.Equal([(EventIds.RateLimitExceeded, LogLevel.Information)], LogEntries);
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
            SetupIncrements(batch, null, Enumerable.Repeat(1L, size).ToArray());
            offset += size;
        }

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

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

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        Assert.True(decision.IsRejected);
        Assert.Equal(
            [
                (names[0], RateLimitResults.Admitted),
                (names[1], RateLimitResults.Admitted),
                (names[2], RateLimitResults.Admitted),
                (names[3], RateLimitResults.Rejected),
            ],
            Judgements
        );
    }

    [Fact]
    public async Task AcquireAsync_WhenAnEarlierLimitRejects_StopsTheBatchThere()
    {
        var first = CreateDescriptor("first", order: 100, usageMeter: "first_meter");
        var second = CreateDescriptor("second", order: 200, usageMeter: "second_meter");
        SetupStage(first, second);
        SetupTenant();
        SetupLimit(MockTenantSettings, GetLimitKey(first.Name), 10);
        SetupLimit(MockTenantSettings, GetLimitKey(second.Name), 20);
        SetupEnvironmentType(MockTenantSettings);
        SetupPrevious("first", 0);
        SetupPrevious("second", 0);
        var firstIncrement = CreateSlidingIncrement("first", bound: 10);
        var secondIncrement = CreateSlidingIncrement("second", bound: 20);
        SetupIncrements([firstIncrement, secondIncrement], 0, 11);

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.True(decision.IsRejected);
        Assert.True(state.IsRefused);
        Assert.Empty(state.UsageMeters);
        Assert.Equal([("first", RateLimitResults.Rejected)], Judgements);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheSelectorReturnsNull_SkipsTheDescriptor()
    {
        var skipped = CreateDescriptor(
            "skipped",
            order: 100,
            usageMeter: "skipped_meter",
            selector: static _ => null
        );
        var applied = CreateDescriptor("applied", order: 200, usageMeter: "applied_meter");
        SetupStage(skipped, applied);
        SetupTenant();
        SetupLimit(MockTenantSettings, GetLimitKey(applied.Name), 10);
        SetupEnvironmentType(MockTenantSettings);
        SetupPrevious("applied", 0);
        var increment = CreateSlidingIncrement("applied", bound: 10);
        SetupIncrements([increment], null, 1);

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.False(decision.IsRejected);
        Assert.Equal(["applied_meter"], state.UsageMeters);
        Assert.Equal([("applied", RateLimitResults.Admitted)], Judgements);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheContextNamesAClient_ReadsTheClientSettings()
    {
        var descriptor = CreateDescriptor("client_limited", usageMeter: "client_meter");
        var mockClientSettings = CreateStrictMock<IReadOnlySettingCollection>();
        SetupLimit(mockClientSettings, GetLimitKey(descriptor.Name), 5);
        SetupEnvironmentType(mockClientSettings);
        var mockClient = CreateStrictMock<OpenIdClient>();
        mockClient.Setup(x => x.Settings).Returns(mockClientSettings.Object).Verifiable();
        SetupStage(descriptor);

        // The tenant's settings provider has no setup: a context that names a client never reads it.
        SetupTenant(readsSettings: false);
        SetupPrevious("client_limited", 0);
        var increment = CreateSlidingIncrement("client_limited", bound: 5);
        SetupIncrements([increment], null, 1);

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            mockClient.Object,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.False(decision.IsRejected);
        Assert.Equal(["client_meter"], state.UsageMeters);
        Assert.Equal([("client_limited", RateLimitResults.Admitted)], Judgements);
    }

    [Fact]
    public async Task AcquireAsync_WhenAFixedWindowIsWithinItsLimit_AdmitsAndAddsItsUsageMeter()
    {
        var descriptor = CreateFixedDescriptor("daily");
        SetupStage(descriptor);
        SetupTenant();
        SetupLimit(MockTenantSettings, GetLimitKey(descriptor.Name), 5);
        SetupLimit(MockTenantSettings, GetOverageKey("daily"), null);
        SetupEnvironmentType(MockTenantSettings);
        var increment = CreateFixedIncrement("daily", limit: 5);
        SetupIncrements([increment], null, 5);

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.False(decision.IsRejected);
        Assert.False(state.IsRefused);
        Assert.Equal(["meter"], state.UsageMeters);
        Assert.Equal([("daily", RateLimitResults.Admitted)], Judgements);
        Assert.Empty(LogEntries);
    }

    [Fact]
    public async Task AcquireAsync_WhenAFixedWindowIsPastItsLimitWithinTheOverage_AdmitsAndAddsTheOverageMeter()
    {
        var descriptor = CreateFixedDescriptor("daily");
        SetupStage(descriptor);
        SetupTenant();
        SetupLimit(MockTenantSettings, GetLimitKey(descriptor.Name), 5);
        SetupLimit(MockTenantSettings, GetOverageKey("daily"), 2);
        SetupEnvironmentType(MockTenantSettings);
        var increment = CreateFixedIncrement("daily", limit: 7);
        SetupIncrements([increment], null, 6);

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.False(decision.IsRejected);
        Assert.False(state.IsRefused);
        Assert.Equal(["meter", "meter_overage"], state.UsageMeters);
        Assert.Equal([("daily", RateLimitResults.Overage)], Judgements);
        Assert.Empty(LogEntries);
    }

    [Fact]
    public async Task AcquireAsync_WhenAFixedWindowIsPastItsLimitAndOverage_RejectsUntilTheWindowEnds()
    {
        var descriptor = CreateFixedDescriptor("daily");
        SetupStage(descriptor);
        SetupTenant();
        SetupLimit(MockTenantSettings, GetLimitKey(descriptor.Name), 5);
        SetupLimit(MockTenantSettings, GetOverageKey("daily"), 2);
        SetupEnvironmentType(MockTenantSettings);
        var increment = CreateFixedIncrement("daily", limit: 7);
        SetupIncrements([increment], 0, 8);

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.True(decision.IsRejected);
        Assert.Equal(new TimeSpan(11, 59, 45), decision.RetryAfter);
        Assert.True(state.IsRefused);
        Assert.Empty(state.UsageMeters);
        Assert.Equal([("daily", RateLimitResults.Rejected)], Judgements);
        Assert.Equal([(EventIds.RateLimitExceeded, LogLevel.Information)], LogEntries);
    }

    [Fact]
    public async Task AcquireAsync_WhenTheStoreThrows_AdmitsEveryLimitUncountedAndLogsAWarning()
    {
        SetupLimitedStage();
        MockCounterService
            .Setup(x => x.ReadAsync(It.IsAny<CoordinationKey>(), null, CancellationToken.None))
            .ThrowsAsync(new InvalidOperationException("The store is unavailable."))
            .Verifiable();

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.False(decision.IsRejected);
        Assert.False(state.IsRefused);
        Assert.Equal(["limited_meter"], state.UsageMeters);
        Assert.Equal([("limited", RateLimitResults.StoreUnavailable)], Judgements);
        Assert.Equal(
            [(RateLimitingEventIds.RateLimitStoreUnavailable, LogLevel.Warning)],
            LogEntries
        );
    }

    [Fact]
    public async Task AcquireAsync_WhenTheStoreThrewWithinTheRetryInterval_AdmitsWithoutCallingIt()
    {
        SetupLimitedStage();
        MockCounterService
            .Setup(x => x.ReadAsync(It.IsAny<CoordinationKey>(), null, CancellationToken.None))
            .ThrowsAsync(new InvalidOperationException("The store is unavailable."))
            .Verifiable(Times.Once);

        await Limiter.AcquireAsync(Stage, MockContext.Object, null, CancellationToken.None);
        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.False(decision.IsRejected);
        Assert.False(state.IsRefused);
        Assert.Equal(["limited_meter"], state.UsageMeters);
        Assert.Equal(
            [
                ("limited", RateLimitResults.StoreUnavailable),
                ("limited", RateLimitResults.StoreUnavailable),
            ],
            Judgements
        );
        Assert.Equal(
            [(RateLimitingEventIds.RateLimitStoreUnavailable, LogLevel.Warning)],
            LogEntries
        );
    }

    [Fact]
    public async Task AcquireAsync_WhenTheStoreAnswersAfterTheRetryInterval_EnforcesAndLogsTheRecovery()
    {
        SetupLimitedStage();
        // The first call fails 50 seconds after Now; the retry interval then ends fifteen seconds into the next window.
        TimeProvider.Advance(TimeSpan.FromSeconds(50));
        var nextWindowStart = WindowStart.AddMinutes(1);
        var previousKey = CreateKey("limited", PartitionValue, WindowStart);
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

        await Limiter.AcquireAsync(Stage, MockContext.Object, null, CancellationToken.None);
        TimeProvider.Advance(DefaultRequestRateLimiter.StoreRetryInterval);
        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.True(decision.IsRejected);
        Assert.True(state.IsRefused);
        Assert.Equal(["limited_meter"], state.UsageMeters);
        Assert.Equal(
            [
                ("limited", RateLimitResults.StoreUnavailable),
                ("limited", RateLimitResults.Rejected),
            ],
            Judgements
        );
        Assert.Equal(
            [
                (RateLimitingEventIds.RateLimitStoreUnavailable, LogLevel.Warning),
                (RateLimitingEventIds.RateLimitStoreRecovered, LogLevel.Information),
                (EventIds.RateLimitExceeded, LogLevel.Information),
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

        var pending = Limiter.AcquireAsync(Stage, MockContext.Object, null, CancellationToken.None);
        TimeProvider.Advance(DefaultRequestRateLimiter.StoreTimeout - TimeSpan.FromTicks(1));
        Assert.False(pending.IsCompleted);
        TimeProvider.Advance(TimeSpan.FromTicks(1));
        var decision = await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        // The abandoned call's eventual failure is observed rather than left unobserved.
        unanswered.SetException(new TimeoutException("The store timed out."));

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.False(decision.IsRejected);
        Assert.Equal(["limited_meter"], state.UsageMeters);
        Assert.Equal([("limited", RateLimitResults.StoreUnavailable)], Judgements);
        Assert.Equal(
            [(RateLimitingEventIds.RateLimitStoreUnavailable, LogLevel.Warning)],
            LogEntries
        );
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
            await Limiter.AcquireAsync(Stage, MockContext.Object, null, cancellationSource.Token)
        );

        // A cancelled call is not a store failure: it opens no breaker and judges nothing.
        Assert.Empty(Judgements);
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

        var context = MockContext.Object;
        var first = await nodeOne.AcquireAsync(Stage, context, null, CancellationToken.None);
        var second = await nodeTwo.AcquireAsync(Stage, context, null, CancellationToken.None);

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
        var descriptor = CreateDescriptor("sliding");
        SetupStage(descriptor);
        SetupTenant();
        SetupLimit(MockTenantSettings, GetLimitKey(descriptor.Name), 2);
        SetupEnvironmentType(MockTenantSettings);
        var nodeOne = CreateLimiter(SharedCounterService);
        var nodeTwo = CreateLimiter(SharedCounterService);

        var context = MockContext.Object;
        await nodeOne.AcquireAsync(Stage, context, null, CancellationToken.None);
        await nodeOne.AcquireAsync(Stage, context, null, CancellationToken.None);
        var interval = TimeSpan.FromMinutes(1);
        TimeProvider.Advance(interval);
        var decision = await nodeTwo.AcquireAsync(Stage, context, null, CancellationToken.None);

        Assert.True(decision.IsRejected);
    }

    [Fact]
    public async Task AcquireAsync_WhenADailyQuotaIsSpreadAcrossNodes_CountsItsLimitAndOverageOnce()
    {
        var descriptor = CreateFixedDescriptor("daily");
        SetupStage(descriptor);
        SetupTenant();
        SetupLimit(MockTenantSettings, GetLimitKey(descriptor.Name), 1);
        var overageKey = GetOverageKey("daily");
        SetupLimit(MockTenantSettings, overageKey, 1);
        SetupEnvironmentType(MockTenantSettings);
        var nodeOne = CreateLimiter(SharedCounterService);
        var nodeTwo = CreateLimiter(SharedCounterService);

        var context = MockContext.Object;
        await nodeOne.AcquireAsync(Stage, context, null, CancellationToken.None);
        await nodeTwo.AcquireAsync(Stage, context, null, CancellationToken.None);
        var third = await nodeOne.AcquireAsync(Stage, context, null, CancellationToken.None);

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

    #endregion

    private sealed class DictionaryTenantRateLimitCatalog(
        Dictionary<string, TenantRateLimit> tenantRateLimits
    ) : ITenantRateLimitCatalog
    {
        public bool TryGet(string name, [NotNullWhen(true)] out TenantRateLimit? tenantRateLimit) =>
            tenantRateLimits.TryGetValue(name, out tenantRateLimit);
    }
}
