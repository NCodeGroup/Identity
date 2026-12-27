// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using Xunit;

namespace NCode.Identity.Coordination.Tests;

public sealed class CoordinationReplayCacheTests : BaseTests, IAsyncLifetime
{
    private static DateTimeOffset Now { get; } = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset NextHour { get; } = Now.AddHours(1);

    private static IOptions<CoordinationHostOptions> HostOptions { get; } =
        Options.Create(new CoordinationHostOptions { Cluster = "test" });

    // The provider and the cache read this clock, so an entry expires when the test moves it.
    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private ServiceProvider ServiceProvider { get; }

    public CoordinationReplayCacheTests()
    {
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<TimeProvider>(TimeProvider);
        serviceCollection.AddLogging();
        serviceCollection.AddMetrics();
        serviceCollection.AddCoordination(builder =>
            builder.AddInProcessProvider().UseSingleNode().Bind(binding)
        );

        ServiceProvider = serviceCollection.BuildServiceProvider();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ServiceProvider.DisposeAsync();

    private CoordinationReplayCache CreateNode()
    {
        var occurrences = ServiceProvider.GetRequiredService<IOccurrenceService>();
        return new CoordinationReplayCache(occurrences, HostOptions, TimeProvider);
    }

    #region TryAddAsync Tests

    [Fact]
    public async Task TryAddAsync_SameKeyTwice_RefusesTheSecond()
    {
        var cache = CreateNode();

        var first = await cache.TryAddAsync("tenant-a", "jti-1", NextHour, CancellationToken.None);
        var second = await cache.TryAddAsync("tenant-a", "jti-1", NextHour, CancellationToken.None);

        Assert.True(first);
        Assert.False(second);
    }

    [Fact]
    public async Task TryAddAsync_SameKeyInTwoTenants_IsRecordedInEach()
    {
        var cache = CreateNode();

        var inA = await cache.TryAddAsync("tenant-a", "jti-1", NextHour, CancellationToken.None);
        var inB = await cache.TryAddAsync("tenant-b", "jti-1", NextHour, CancellationToken.None);
        var again = await cache.TryAddAsync("tenant-a", "jti-1", NextHour, CancellationToken.None);

        Assert.True(inA);
        Assert.True(inB);
        Assert.False(again);
    }

    [Fact]
    public async Task TryAddAsync_TwoNodes_ShareTheRecord()
    {
        var first = CreateNode();
        var second = CreateNode();

        var added = await first.TryAddAsync("tenant-a", "jti-1", NextHour, CancellationToken.None);
        var replayed = await second.TryAddAsync(
            "tenant-a",
            "jti-1",
            NextHour,
            CancellationToken.None
        );

        Assert.True(added);
        Assert.False(replayed);
    }

    [Fact]
    public async Task TryAddAsync_WithoutPartition_SameKeyTwice_RefusesTheSecond()
    {
        var cache = CreateNode();

        var first = await cache.TryAddAsync("jti-1", NextHour, CancellationToken.None);
        var second = await cache.TryAddAsync("jti-1", NextHour, CancellationToken.None);

        Assert.True(first);
        Assert.False(second);
    }

    [Fact]
    public async Task TryAddAsync_ExpiredEntry_IsRefused()
    {
        var cache = CreateNode();
        var expired = Now.AddMinutes(-1);

        var added = await cache.TryAddAsync("tenant-a", "jti-1", expired, CancellationToken.None);

        Assert.False(added);
    }

    [Fact]
    public async Task TryAddAsync_EntryAtItsExpiry_IsRefused()
    {
        var cache = CreateNode();

        var added = await cache.TryAddAsync("tenant-a", "jti-1", Now, CancellationToken.None);

        Assert.False(added);
    }

    [Fact]
    public async Task TryAddAsync_JustBeforeTheEntryExpires_RefusesTheKey()
    {
        var cache = CreateNode();
        var expiresAt = Now.AddMinutes(5);
        var almostLifetime = TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1);

        var first = await cache.TryAddAsync("tenant-a", "jti-1", expiresAt, CancellationToken.None);
        TimeProvider.Advance(almostLifetime);
        var second = await cache.TryAddAsync("tenant-a", "jti-1", NextHour, CancellationToken.None);

        Assert.True(first);
        Assert.False(second);
    }

    [Fact]
    public async Task TryAddAsync_WhenTheEntryExpired_AddsTheKeyAgain()
    {
        var cache = CreateNode();
        var expiresAt = Now.AddMinutes(5);
        var lifetime = TimeSpan.FromMinutes(5);

        var first = await cache.TryAddAsync("tenant-a", "jti-1", expiresAt, CancellationToken.None);
        TimeProvider.Advance(lifetime);
        var second = await cache.TryAddAsync("tenant-a", "jti-1", NextHour, CancellationToken.None);

        Assert.True(first);
        Assert.True(second);
    }

    [Fact]
    public async Task TryAddAsync_WhenPresentedConcurrently_AddsTheKeyExactlyOnce()
    {
        const int presentations = 8;
        var gate = new TaskCompletionSource();
        var nodes = Enumerable.Range(0, presentations).Select(_ => CreateNode()).ToArray();

        var tasks = nodes
            .Select(async node =>
            {
                await gate.Task;
                return await node.TryAddAsync(
                    "tenant-a",
                    "jti-1",
                    NextHour,
                    CancellationToken.None
                );
            })
            .ToArray();
        gate.SetResult();
        var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, results.Count(added => added));
    }

    [Fact]
    public async Task TryAddAsync_WhenTheProviderFails_Throws()
    {
        var failure = new InvalidOperationException("provider unavailable");
        var mockOccurrences = CreateStrictMock<IOccurrenceService>();
        mockOccurrences
            .Setup(x =>
                x.TryRecordAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<TimeToLive>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Throws(failure)
            .Verifiable();
        var cache = new CoordinationReplayCache(mockOccurrences.Object, HostOptions, TimeProvider);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await cache.TryAddAsync("tenant-a", "jti-1", NextHour, CancellationToken.None)
        );

        Assert.Same(failure, thrown);
    }

    [Fact]
    public async Task TryAddAsync_NullKey_Throws()
    {
        var cache = CreateNode();

        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await cache.TryAddAsync("tenant-a", null!, NextHour, CancellationToken.None)
        );
    }

    #endregion
}
