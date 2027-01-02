// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// Proves that <see cref="OffsetTimeProvider"/> moves its time of day and its timestamps together, so a record that
/// expires by the clock's timestamps expires once a test moves the clock.
/// </summary>
public sealed class OffsetTimeProviderTests
{
    #region Advance Tests

    [Fact]
    public void Advance_WhenCalled_MovesTheTimeOfDayAndTheTimestampsForward()
    {
        var clock = new OffsetTimeProvider();
        var before = TimeProvider.System.GetUtcNow();
        var started = clock.GetTimestamp();

        clock.Advance(TimeSpan.FromMinutes(16));

        Assert.True(clock.GetUtcNow() >= before.AddMinutes(16));
        Assert.True(clock.GetElapsedTime(started) >= TimeSpan.FromMinutes(16));
    }

    [Fact]
    public void Advance_WhenNegative_Throws()
    {
        var clock = new OffsetTimeProvider();

        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromSeconds(-1)));
    }

    #endregion
}
