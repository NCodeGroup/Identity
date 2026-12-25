// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;
using Xunit;

namespace NCode.Identity.OpenId.GlobalDirectory.Tests;

// Pins this copy of the helper to the same name and window as the copies in Core and Authentication, which Core.Tests'
// PeriodicPassClaimsTests pins.
public sealed class PeriodicPassClaimsTests
{
    private static DateTimeOffset Now { get; } = new(2026, 12, 25, 12, 0, 30, TimeSpan.Zero);

    private static TimeSpan Interval { get; } = TimeSpan.FromMinutes(1);

    [Fact]
    public void Constants_MatchTheOtherCopies()
    {
        Assert.Equal("periodic-pass", PeriodicPassClaims.Purpose);
        Assert.Equal(TimeSpan.FromMinutes(1), PeriodicPassClaims.SkewAllowance);
    }

    [Fact]
    public void CreateName_AppendsThePurposeAndThePassToTheHostKeyspace()
    {
        var hostOptions = new CoordinationHostOptions { Cluster = "openid" };
        hostOptions.KeyspaceSegments.Add("eu");
        var expected = new Keyspace("openid", "eu").CreateKey("periodic-pass", "pass-1");

        var name = PeriodicPassClaims.CreateName(hostOptions, "pass-1");

        Assert.Equal(expected, name);
    }

    [Fact]
    public void GetWindow_ReturnsTheIntervalThatHoldsTheInstant()
    {
        var expected = TimeWindow.Containing(Now, Interval);

        var window = PeriodicPassClaims.GetWindow(Now, Interval);

        Assert.Equal(expected, window);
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
}
