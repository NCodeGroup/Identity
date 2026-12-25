// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NCode.Coordination;
using NCode.Identity.OpenId.Coordination;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

public sealed class PeriodicPassClaimsTests : IAsyncLifetime
{
    private static DateTimeOffset Now { get; } = new(2026, 12, 25, 12, 0, 30, TimeSpan.Zero);

    private static TimeSpan Interval { get; } = TimeSpan.FromMinutes(1);

    private static CoordinationHostOptions HostOptions { get; } = new() { Cluster = "openid" };

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private ServiceProvider ServiceProvider { get; }

    public PeriodicPassClaimsTests()
    {
        ServiceProvider = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ServiceProvider.DisposeAsync();

    private ValueTask<bool> ClaimAsync(string pass, CancellationToken cancellationToken = default)
    {
        var claimService = ServiceProvider.GetRequiredService<IClaimService>();
        var now = TimeProvider.GetUtcNow();
        return PeriodicPassClaims.TryClaimAsync(
            claimService,
            HostOptions,
            pass,
            Interval,
            now,
            cancellationToken
        );
    }

    #region CreateName Tests

    [Fact]
    public void CreateName_AppendsThePurposeAndThePassToTheHostKeyspace()
    {
        var hostOptions = new CoordinationHostOptions { Cluster = "openid" };
        hostOptions.KeyspaceSegments.Add("eu");
        var keyspace = new Keyspace("openid", "eu");
        var expected = keyspace.CreateKey("periodic-pass", "pass-1");

        var name = PeriodicPassClaims.CreateName(hostOptions, "pass-1");

        Assert.Equal(expected, name);
    }

    #endregion

    #region GetWindow Tests

    [Fact]
    public void GetWindow_ReturnsTheIntervalThatHoldsTheInstant()
    {
        var expected = TimeWindow.Containing(Now, Interval);

        var window = PeriodicPassClaims.GetWindow(Now, Interval);

        Assert.Equal(expected, window);
        Assert.True(window.Start <= Now);
        Assert.True(Now < window.End);
    }

    [Fact]
    public void GetWindow_WhenTheIntervalHasATickBelowAMillisecond_DropsIt()
    {
        var length = TimeSpan.FromMilliseconds(1500);
        var interval = length + TimeSpan.FromTicks(1);
        var expected = TimeWindow.Containing(Now, length);

        var window = PeriodicPassClaims.GetWindow(Now, interval);

        Assert.Equal(expected, window);
    }

    #endregion

    #region TryClaimAsync Tests

    [Fact]
    public async Task TryClaimAsync_WhenNoNodeClaimedTheWindow_ClaimsIt()
    {
        var claimed = await ClaimAsync("pass-1");

        Assert.True(claimed);
    }

    [Fact]
    public async Task TryClaimAsync_WhenAnotherNodeClaimedTheWindow_RefusesIt()
    {
        await ClaimAsync("pass-1");

        var claimed = await ClaimAsync("pass-1");

        Assert.False(claimed);
    }

    [Fact]
    public async Task TryClaimAsync_WhenAnotherPassClaimedTheWindow_ClaimsIt()
    {
        await ClaimAsync("pass-1");

        var claimed = await ClaimAsync("pass-2");

        Assert.True(claimed);
    }

    [Fact]
    public async Task TryClaimAsync_InTheNextWindow_ClaimsIt()
    {
        await ClaimAsync("pass-1");
        TimeProvider.Advance(Interval);

        var claimed = await ClaimAsync("pass-1");

        Assert.True(claimed);
    }

    #endregion
}
