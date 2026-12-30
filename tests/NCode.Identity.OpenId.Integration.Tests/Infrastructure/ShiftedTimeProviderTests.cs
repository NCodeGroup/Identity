// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// Proves that <see cref="ShiftedTimeProvider"/> stands still at the start of a minute until a test moves it, so the
/// requests of a rate limit test fall in one fixed one-minute window however long the test takes between them.
/// </summary>
public sealed class ShiftedTimeProviderTests
{
    #region GetUtcNow Tests

    [Fact]
    public void GetUtcNow_WhenCreated_IsTheStartOfAMinute()
    {
        var clock = new ShiftedTimeProvider();

        var ticksIntoTheMinute = clock.GetUtcNow().UtcTicks % TimeSpan.TicksPerMinute;

        Assert.Equal(0L, ticksIntoTheMinute);
    }

    [Fact]
    public void GetUtcNow_WhenTheSystemClockMoves_StandsStill()
    {
        var clock = new ShiftedTimeProvider();
        var created = clock.GetUtcNow();
        var systemCreated = TimeProvider.System.GetUtcNow();

        var moved = SpinWait.SpinUntil(
            () => TimeProvider.System.GetUtcNow() > systemCreated,
            TimeSpan.FromSeconds(5)
        );

        Assert.True(moved);
        Assert.Equal(created, clock.GetUtcNow());
    }

    #endregion
}
