// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace NCode.Identity.Dispatch;

public class DispatchBackoffTests
{
    #region ComputeCeiling Tests

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    public void ComputeCeiling_WhenAttemptsGrow_MultipliesByTheFactor(
        int attempt,
        int expectedSeconds
    )
    {
        var options = new DispatchOptions
        {
            InitialBackoff = TimeSpan.FromSeconds(2),
            BackoffFactor = 2.0,
            MaxBackoff = TimeSpan.FromMinutes(5),
        };

        var ceiling = DispatchBackoff.ComputeCeiling(options, attempt);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), ceiling);
    }

    [Fact]
    public void ComputeCeiling_WhenPastTheMaximum_ReturnsTheMaximum()
    {
        var options = new DispatchOptions
        {
            InitialBackoff = TimeSpan.FromSeconds(2),
            BackoffFactor = 2.0,
            MaxBackoff = TimeSpan.FromSeconds(10),
        };

        var ceiling = DispatchBackoff.ComputeCeiling(options, 10);

        Assert.Equal(TimeSpan.FromSeconds(10), ceiling);
    }

    #endregion

    #region ComputeFullJitter Tests

    [Fact]
    public void ComputeFullJitter_Always_StaysWithinZeroAndTheCeiling()
    {
        var options = new DispatchOptions
        {
            InitialBackoff = TimeSpan.FromSeconds(2),
            BackoffFactor = 2.0,
            MaxBackoff = TimeSpan.FromMinutes(5),
        };
        var random = new Random(1337);
        var ceiling = DispatchBackoff.ComputeCeiling(options, 3);

        for (var draw = 0; draw < 1000; draw++)
        {
            var delay = DispatchBackoff.ComputeFullJitter(options, 3, random);

            Assert.InRange(delay, TimeSpan.Zero, ceiling);
        }
    }

    #endregion
}
