// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Clients;

public sealed class DefaultClientAuthenticationAttemptLimiterTests : BaseTests, IAsyncLifetime
{
    private const string TenantId = "tenant-1";

    private const string ClientId = "client-1";

    private const int ClientLimit = 3;

    private const int AddressLimit = 5;

    private static TimeSpan Window { get; } = TimeSpan.FromMinutes(15);

    // Five minutes into a fifteen-minute window, so the window ends ten minutes later.
    private static DateTimeOffset Now { get; } = new(2026, 11, 3, 12, 5, 0, TimeSpan.Zero);

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private FakeLogger<DefaultClientAuthenticationAttemptLimiter> Logger { get; } = new();

    private ServiceProvider CoordinationServices { get; }

    private ICounterService SharedCounterService { get; }

    private TenantKeyspaces Keyspaces { get; } = SingleNodeCoordination.CreateTenantKeyspaces();

    private CountingCounterService CounterService { get; }

    private DefaultClientAuthenticationAttemptLimiter Limiter { get; }

    public DefaultClientAuthenticationAttemptLimiterTests()
    {
        CoordinationServices = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
        SharedCounterService = CoordinationServices.GetRequiredService<ICounterService>();
        CounterService = new CountingCounterService(SharedCounterService);
        Limiter = CreateLimiter(CounterService);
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

    private DefaultClientAuthenticationAttemptLimiter CreateLimiter(
        ICounterService counterService
    ) => new(counterService, Keyspaces, TimeProvider, Logger);

    #region Scaffolding

    // A request with a remote address reads its tenant's three settings; one without reads none, and reads the tenant
    // id only for the one warning a limiter logs, so a test of that path gives the limiter one context.
    private OpenIdContext CreateContext(string? remoteAddress)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = remoteAddress is null
            ? null
            : IPAddress.Parse(remoteAddress);

        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();

        if (remoteAddress is not null)
        {
            var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
            mockSettings
                .Setup(x => x.GetValue(OpenIdSettingKeys.ClientAuthenticationFailedAttemptsLimit))
                .Returns(ClientLimit)
                .Verifiable();
            mockSettings
                .Setup(x =>
                    x.GetValue(OpenIdSettingKeys.ClientAuthenticationFailedAttemptsAddressLimit)
                )
                .Returns(AddressLimit)
                .Verifiable();
            mockSettings
                .Setup(x => x.GetValue(OpenIdSettingKeys.ClientAuthenticationFailedAttemptsWindow))
                .Returns(Window)
                .Verifiable();

            var mockProvider = CreateStrictMock<IReadOnlySettingCollectionProvider>();
            mockProvider.SetupGet(x => x.Collection).Returns(mockSettings.Object).Verifiable();
            mockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
        }

        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.SetupGet(x => x.Http).Returns(httpContext).Verifiable();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        return mockContext.Object;
    }

    private async ValueTask RecordFailuresAsync(
        string remoteAddress,
        string? clientId,
        int count,
        CancellationToken cancellationToken
    )
    {
        for (var i = 0; i < count; i++)
            await Limiter.RecordFailureAsync(
                CreateContext(remoteAddress),
                clientId,
                cancellationToken
            );
    }

    #endregion

    #region CheckAsync Tests

    [Fact]
    public async Task CheckAsync_WithoutFailures_AdmitsWithOneRead()
    {
        var decision = await Limiter.CheckAsync(
            CreateContext("203.0.113.5"),
            ClientId,
            CancellationToken.None
        );

        Assert.False(decision.IsRejected);
        Assert.Equal(1, CounterService.ReadCount);
    }

    [Fact]
    public async Task CheckAsync_WithoutARemoteAddress_AdmitsWithoutReading()
    {
        var mockCounterService = CreateStrictMock<ICounterService>();
        var limiter = CreateLimiter(mockCounterService.Object);

        var decision = await limiter.CheckAsync(
            CreateContext(null),
            ClientId,
            CancellationToken.None
        );

        Assert.False(decision.IsRejected);
    }

    [Fact]
    public async Task CheckAsync_WithoutARemoteAddress_WarnsOnce()
    {
        // The limit is off for every request such a host sees, so the operator is told once, never per request.
        var mockCounterService = CreateStrictMock<ICounterService>();
        var limiter = CreateLimiter(mockCounterService.Object);
        var context = CreateContext(null);

        await limiter.CheckAsync(context, ClientId, CancellationToken.None);
        await limiter.RecordFailureAsync(context, ClientId, CancellationToken.None);
        await limiter.CheckAsync(context, ClientId, CancellationToken.None);

        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(
            EventIds.ClientAuthenticationAttemptLimitSkippedWithoutRemoteAddress,
            record.Id.Id
        );
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.Contains(TenantId, record.Message, StringComparison.Ordinal);
        Assert.Contains("'ForwardedHeaders'", record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ReverseProxy", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckAsync_WhenTheAddressAndClientReachedTheLimit_RefusesUntilTheWindowEnds()
    {
        await RecordFailuresAsync("203.0.113.5", ClientId, ClientLimit, CancellationToken.None);

        var decision = await Limiter.CheckAsync(
            CreateContext("203.0.113.5"),
            ClientId,
            CancellationToken.None
        );

        Assert.True(decision.IsRejected);
        Assert.Equal(TimeSpan.FromMinutes(10), decision.RetryAfter);
    }

    [Fact]
    public async Task CheckAsync_WhenBelowTheClientLimit_Admits()
    {
        await RecordFailuresAsync("203.0.113.5", ClientId, ClientLimit - 1, CancellationToken.None);

        var decision = await Limiter.CheckAsync(
            CreateContext("203.0.113.5"),
            ClientId,
            CancellationToken.None
        );

        Assert.False(decision.IsRejected);
    }

    [Fact]
    public async Task CheckAsync_WhenTheClientReachedTheLimitFromAnotherAddress_Admits()
    {
        await RecordFailuresAsync("203.0.113.5", ClientId, ClientLimit, CancellationToken.None);

        var decision = await Limiter.CheckAsync(
            CreateContext("198.51.100.7"),
            ClientId,
            CancellationToken.None
        );

        Assert.False(decision.IsRejected);
    }

    [Fact]
    public async Task CheckAsync_WhenTheAddressReachedTheLimitForAnotherClient_AdmitsThisClient()
    {
        await RecordFailuresAsync("203.0.113.5", "client-2", ClientLimit, CancellationToken.None);

        var decision = await Limiter.CheckAsync(
            CreateContext("203.0.113.5"),
            ClientId,
            CancellationToken.None
        );

        Assert.False(decision.IsRejected);
    }

    [Fact]
    public async Task CheckAsync_WhenTheAddressReachedItsLimitAcrossClients_RefusesEveryClient()
    {
        for (var i = 0; i < AddressLimit; i++)
            await RecordFailuresAsync("203.0.113.5", $"guessed-{i}", 1, CancellationToken.None);

        var decision = await Limiter.CheckAsync(
            CreateContext("203.0.113.5"),
            ClientId,
            CancellationToken.None
        );

        Assert.True(decision.IsRejected);
    }

    [Fact]
    public async Task CheckAsync_WhenTheAddressReachedItsLimit_RefusesARequestThatNamesNoClient()
    {
        await RecordFailuresAsync("203.0.113.5", null, AddressLimit, CancellationToken.None);

        var decision = await Limiter.CheckAsync(
            CreateContext("203.0.113.5"),
            null,
            CancellationToken.None
        );

        Assert.True(decision.IsRejected);
    }

    [Fact]
    public async Task CheckAsync_WhenAnIPv6AddressOfTheSameSlash64ReachedTheLimit_Refuses()
    {
        await RecordFailuresAsync("2001:db8:1:2::1", ClientId, ClientLimit, CancellationToken.None);

        var decision = await Limiter.CheckAsync(
            CreateContext("2001:db8:1:2::ffff"),
            ClientId,
            CancellationToken.None
        );

        Assert.True(decision.IsRejected);
    }

    [Fact]
    public async Task CheckAsync_AfterTheWindowEnds_Admits()
    {
        await RecordFailuresAsync("203.0.113.5", ClientId, ClientLimit, CancellationToken.None);
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        var decision = await Limiter.CheckAsync(
            CreateContext("203.0.113.5"),
            ClientId,
            CancellationToken.None
        );

        Assert.False(decision.IsRejected);
    }

    [Fact]
    public async Task CheckAsync_WhenRefused_MarksTheRequestRefusedAndLogsThePartition()
    {
        await RecordFailuresAsync("203.0.113.5", ClientId, ClientLimit, CancellationToken.None);
        var context = CreateContext("203.0.113.5");

        await Limiter.CheckAsync(context, ClientId, CancellationToken.None);

        Assert.True(RateLimitRequestState.Get(context.Http).IsRefused);
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(EventIds.ClientAuthenticationAttemptLimitReached, record.Id.Id);
        Assert.Contains(
            DefaultClientAuthenticationAttemptLimiter.AddressClientPartition,
            record.Message
        );
        Assert.DoesNotContain(ClientId, record.Message);
        Assert.DoesNotContain("203.0.113.5", record.Message);
    }

    [Fact]
    public async Task CheckAsync_AskedTwiceInOneRequest_ReadsEachCounterOnce()
    {
        await RecordFailuresAsync("203.0.113.5", ClientId, ClientLimit - 1, CancellationToken.None);
        var context = CreateContext("203.0.113.5");

        await Limiter.CheckAsync(context, ClientId, CancellationToken.None);
        await Limiter.CheckAsync(context, ClientId, CancellationToken.None);

        Assert.Equal(1, CounterService.ReadCount);
    }

    [Fact]
    public async Task CheckAsync_WhenTheStoreThrows_Propagates()
    {
        var mockCounterService = CreateStrictMock<ICounterService>();
        mockCounterService
            .Setup(x => x.ReadAsync(It.IsAny<CoordinationKey>(), null, CancellationToken.None))
            .ThrowsAsync(new InvalidOperationException("store down"))
            .Verifiable();
        var limiter = CreateLimiter(mockCounterService.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await limiter.CheckAsync(CreateContext("203.0.113.5"), ClientId, CancellationToken.None)
        );
    }

    #endregion

    #region RecordFailureAsync Tests

    [Fact]
    public async Task RecordFailureAsync_CountsBothPartitionsInOneCall()
    {
        await Limiter.RecordFailureAsync(
            CreateContext("203.0.113.5"),
            ClientId,
            CancellationToken.None
        );

        Assert.Equal(1, CounterService.IncrementCallCount);
        var windowStart = new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);
        var keyspace = Keyspaces.ForTenant(TenantId);
        var addressKey = DefaultClientAuthenticationAttemptLimiter.CreateAddressKey(
            keyspace,
            "203.0.113.5",
            windowStart
        );
        var addressClientKey = DefaultClientAuthenticationAttemptLimiter.CreateAddressClientKey(
            keyspace,
            "203.0.113.5",
            ClientId,
            windowStart
        );
        var addressCount = await SharedCounterService.ReadAsync(
            addressKey,
            null,
            CancellationToken.None
        );
        var addressClientCount = await SharedCounterService.ReadAsync(
            addressClientKey,
            null,
            CancellationToken.None
        );
        Assert.Equal(1, addressCount);
        Assert.Equal(1, addressClientCount);
    }

    [Fact]
    public async Task RecordFailureAsync_WithoutARemoteAddress_CountsNothing()
    {
        var mockCounterService = CreateStrictMock<ICounterService>();
        var limiter = CreateLimiter(mockCounterService.Object);

        await limiter.RecordFailureAsync(CreateContext(null), ClientId, CancellationToken.None);
    }

    #endregion

    #region Shared Store Tests

    [Fact]
    public async Task CheckAsync_WhenFailuresAreSpreadAcrossNodes_RefusesOnEveryNode()
    {
        var nodeOne = CreateLimiter(SharedCounterService);
        var nodeTwo = CreateLimiter(SharedCounterService);
        for (var i = 0; i < ClientLimit; i++)
        {
            var node = i % 2 == 0 ? nodeOne : nodeTwo;
            var failureContext = CreateContext("203.0.113.5");
            await node.RecordFailureAsync(failureContext, ClientId, CancellationToken.None);
        }

        var contextOne = CreateContext("203.0.113.5");
        var decisionOne = await nodeOne.CheckAsync(contextOne, ClientId, CancellationToken.None);
        var contextTwo = CreateContext("203.0.113.5");
        var decisionTwo = await nodeTwo.CheckAsync(contextTwo, ClientId, CancellationToken.None);

        Assert.True(decisionOne.IsRejected);
        Assert.True(decisionTwo.IsRejected);
    }

    [Fact]
    public async Task CheckAsync_WhenFailuresAreSpreadAcrossNodesBelowTheLimit_Admits()
    {
        var nodeOne = CreateLimiter(SharedCounterService);
        var nodeTwo = CreateLimiter(SharedCounterService);
        var failureContextOne = CreateContext("203.0.113.5");
        await nodeOne.RecordFailureAsync(failureContextOne, ClientId, CancellationToken.None);
        var failureContextTwo = CreateContext("203.0.113.5");
        await nodeTwo.RecordFailureAsync(failureContextTwo, ClientId, CancellationToken.None);

        var checkContext = CreateContext("203.0.113.5");
        var decision = await nodeOne.CheckAsync(checkContext, ClientId, CancellationToken.None);

        Assert.False(decision.IsRejected);
    }

    #endregion
}
