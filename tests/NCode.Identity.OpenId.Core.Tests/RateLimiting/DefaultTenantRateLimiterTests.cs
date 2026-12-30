// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Primitives;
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
using NCode.LiveCollections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.RateLimiting;

// The tenant rate limiter judges through the request rate limiter AddRateLimitingServices() registers, over the
// descriptors and tenant limits of the test's own, as a node of a deployment does.
public sealed class DefaultTenantRateLimiterTests : BaseTests, IAsyncLifetime
{
    private const string TenantId = "tenant-1";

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

    private List<RateLimitDescriptor> Descriptors { get; } = [];

    private Mock<ICounterService> MockCounterService { get; }

    private ServiceProvider CoordinationServices { get; }

    private ICounterService SharedCounterService { get; }

    private TenantKeyspaces Keyspaces { get; } = SingleNodeCoordination.CreateTenantKeyspaces();

    private IMeterFactory MeterFactory { get; }

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private Mock<OpenIdContext> MockContext { get; }

    private Mock<IReadOnlySettingCollection> MockTenantSettings { get; }

    private DefaultHttpContext HttpContext { get; } = new();

    private Dictionary<string, TenantRateLimit> TenantRateLimits { get; } = [];

    // One collector holds both loggers' entries, in the order they were logged.
    private FakeLogCollector LogCollector { get; } = new();

    private DefaultTenantRateLimiter? BuiltLimiter { get; set; }

    // Each limiter's service provider, disposed with the test.
    private List<ServiceProvider> LimiterServices { get; } = [];

    // The limiter is built once the test has declared its descriptors, since the catalog reads them when it is built.
    private DefaultTenantRateLimiter Limiter =>
        BuiltLimiter ??= CreateLimiter(MockCounterService.Object);

    private ServiceProvider MetricsProvider { get; }

    private MetricCollector<long> Collector { get; }

    private List<(string? Partition, string? Result)> Judgements =>
        Collector
            .GetMeasurementSnapshot()
            .Select(measurement =>
                (
                    measurement.Tags.GetValueOrDefault(PartitionAttribute) as string,
                    measurement.Tags.GetValueOrDefault(ResultAttribute) as string
                )
            )
            .ToList();

    private List<(int EventId, LogLevel Level)> LogEntries =>
        LogCollector.GetSnapshot().Select(record => (record.Id.Id, record.Level)).ToList();

    public DefaultTenantRateLimiterTests()
    {
        // The meter factory scopes the meter to this test, so the collector sees only this limiter's measurements.
        MetricsProvider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var meterFactory = MetricsProvider.GetRequiredService<IMeterFactory>();
        Collector = new MetricCollector<long>(meterFactory, MeterName, RequestsName);

        MockCounterService = CreateStrictMock<ICounterService>();
        CoordinationServices = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
        SharedCounterService = CoordinationServices.GetRequiredService<ICounterService>();
        MeterFactory = meterFactory;
        MockContext = CreateStrictMock<OpenIdContext>();
        MockTenantSettings = CreateStrictMock<IReadOnlySettingCollection>();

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
        foreach (var limiterServices in LimiterServices)
            await limiterServices.DisposeAsync();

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

    private void SetupStage(params RateLimitDescriptor[] descriptors) =>
        Descriptors.AddRange(descriptors);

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

    // Each tenant rate limiter judges through a request rate limiter of its own, as a node of a deployment does.
    private DefaultTenantRateLimiter CreateLimiter(ICounterService counterService)
    {
        var dataSource = new StaticDataSource<RateLimitDescriptor>(Descriptors);
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<TimeProvider>(TimeProvider);
        serviceCollection.AddSingleton(counterService);
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<ICollectionDataSource<RateLimitDescriptor>>(dataSource);
        serviceCollection.AddSingleton(MeterFactory);
        serviceCollection.AddRateLimitingServices();
        var options = new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true };
        var serviceProvider = serviceCollection.BuildServiceProvider(options);
        LimiterServices.Add(serviceProvider);

        var rateLimiter = serviceProvider.GetRequiredService<IRequestRateLimiter>();
        var tenantCatalog = new DictionaryTenantRateLimitCatalog(TenantRateLimits);
        var logger = new FakeLogger<DefaultTenantRateLimiter>(LogCollector);
        return new DefaultTenantRateLimiter(rateLimiter, tenantCatalog, Keyspaces, logger);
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
        Assert.Equal(RequestsUnit, Collector.Instrument?.Unit);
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
    public async Task AcquireAsync_WhenALimitAdmits_AddsItsUsageMeterAndCountsTheJudgement()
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
    public async Task AcquireAsync_WhenALimitRejects_MarksTheRequestRefusedAndLogsTheRefusal()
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

    [Fact]
    public async Task AcquireAsync_WhenTheSelectorReturnsNull_DoesNotAddItsUsageMeter()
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
    public async Task AcquireAsync_WhenAFixedWindowIsPastItsLimitAndOverage_MarksTheRequestRefused()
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
    public async Task AcquireAsync_WhenTheStoreThrows_AddsTheUsageMeterAndCountsTheUncountedJudgement()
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
    }

    [Fact]
    public async Task AcquireAsync_WhenNoTenantLimitIsRegistered_JudgesTheDescriptorDefaultLimit()
    {
        var descriptor = new RateLimitDescriptor
        {
            Name = "defaulted",
            Surfaces = [OpenIdRateLimitSurfaces.OpenId],
            Stage = Stage,
            Window = TimeSpan.FromMinutes(1),
            IsSliding = true,
            DefaultLimit = 1,
            PartitionValueSelector = static _ => PartitionValue,
        };
        SetupStage(descriptor);
        SetupTenant();
        SetupEnvironmentType(MockTenantSettings);
        var limiter = CreateLimiter(SharedCounterService);

        var context = MockContext.Object;
        var first = await limiter.AcquireAsync(Stage, context, null, CancellationToken.None);
        var second = await limiter.AcquireAsync(Stage, context, null, CancellationToken.None);

        Assert.False(first.IsRejected);
        Assert.True(second.IsRejected);
        Assert.Equal(
            [("defaulted", RateLimitResults.Admitted), ("defaulted", RateLimitResults.Rejected)],
            Judgements
        );
    }

    [Fact]
    public async Task AcquireAsync_WhenNoTenantLimitIsRegisteredAndNoDefaultLimit_AdmitsWithoutTheStore()
    {
        var descriptor = new RateLimitDescriptor
        {
            Name = "unregistered",
            Surfaces = [OpenIdRateLimitSurfaces.OpenId],
            Stage = Stage,
            Window = TimeSpan.FromMinutes(1),
            IsSliding = true,
            PartitionValueSelector = static _ => PartitionValue,
        };
        SetupStage(descriptor);

        // The counter service has no setup: a stage with no allowance never calls the store.
        SetupTenant(readsTenantId: false);

        var decision = await Limiter.AcquireAsync(
            Stage,
            MockContext.Object,
            null,
            CancellationToken.None
        );

        var state = RateLimitRequestState.Get(HttpContext);
        Assert.False(decision.IsRejected);
        Assert.Empty(state.UsageMeters);
        Assert.Empty(Judgements);
    }

    #endregion

    private sealed class DictionaryTenantRateLimitCatalog(
        Dictionary<string, TenantRateLimit> tenantRateLimits
    ) : ITenantRateLimitCatalog
    {
        public bool TryGet(string name, [NotNullWhen(true)] out TenantRateLimit? tenantRateLimit) =>
            tenantRateLimits.TryGetValue(name, out tenantRateLimit);
    }

    private sealed class StaticDataSource<T>(IEnumerable<T> items) : ICollectionDataSource<T>
    {
        public IEnumerable<T> Collection { get; } = items;

        public IChangeToken GetChangeToken() => NullChangeToken.Singleton;
    }
}
