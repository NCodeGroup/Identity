// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

public sealed class CoordinationTimeToLivesTests
{
    private static DateTimeOffset Now { get; } = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    #region TryCreateUntil Tests

    [Fact]
    public void TryCreateUntil_WhenTheExpiryIsNow_ReturnsFalse()
    {
        var created = CoordinationTimeToLives.TryCreateUntil(Now, Now, out var timeToLive);

        Assert.False(created);
        Assert.Null(timeToLive);
    }

    [Fact]
    public void TryCreateUntil_WhenTheExpiryIsOneTickAway_ReturnsThatDuration()
    {
        var oneTick = TimeSpan.FromTicks(1);

        var created = CoordinationTimeToLives.TryCreateUntil(
            Now + oneTick,
            Now,
            out var timeToLive
        );

        Assert.True(created);
        Assert.Equal(new TimeToLive(oneTick), timeToLive);
    }

    [Fact]
    public void TryCreateUntil_WhenTheDurationIsTheMaximum_ReturnsItUnchanged()
    {
        var expiresWhen = Now + TimeToLive.MaxDuration;

        var created = CoordinationTimeToLives.TryCreateUntil(expiresWhen, Now, out var timeToLive);

        Assert.True(created);
        Assert.Equal(new TimeToLive(TimeToLive.MaxDuration), timeToLive);
    }

    [Fact]
    public void TryCreateUntil_WhenTheDurationIsOneTickPastTheMaximum_CapsIt()
    {
        var expiresWhen = Now + TimeToLive.MaxDuration + TimeSpan.FromTicks(1);

        var created = CoordinationTimeToLives.TryCreateUntil(expiresWhen, Now, out var timeToLive);

        Assert.True(created);
        Assert.Equal(new TimeToLive(TimeToLive.MaxDuration), timeToLive);
    }

    #endregion
}
