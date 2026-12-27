// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using Xunit;

namespace NCode.Identity.Coordination.Tests;

public sealed class CoordinationReplayCacheTests : IAsyncLifetime
{
    private static DateTimeOffset NextHour => DateTimeOffset.UtcNow.AddHours(1);

    private ServiceProvider ServiceProvider { get; }

    public CoordinationReplayCacheTests()
    {
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);

        var serviceCollection = new ServiceCollection();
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
        var hostOptions = Options.Create(new CoordinationHostOptions { Cluster = "test" });
        return new CoordinationReplayCache(occurrences, hostOptions, TimeProvider.System);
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
        var expired = DateTimeOffset.UtcNow.AddMinutes(-1);

        var added = await cache.TryAddAsync("tenant-a", "jti-1", expired, CancellationToken.None);

        Assert.False(added);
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
