// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// A clock that stands still at the start of the minute after the one it is created in until a test moves it forward,
/// so every request of a rate limit test is judged in one fixed one-minute window however long the test takes between
/// them, and a test reaches the next window without waiting for it. Only the time of day stands still: the timers and
/// the timestamps are the system's, which the host's background work runs on.
/// </summary>
public sealed class ShiftedTimeProvider : TimeProvider
{
    /// <summary>
    /// Gets the time the clock stands at.
    /// </summary>
    private DateTimeOffset Now { get; set; } = GetNextMinute(System.GetUtcNow());

    /// <summary>
    /// Moves the clock forward.
    /// </summary>
    /// <param name="offset">How far to move it.</param>
    public void Shift(TimeSpan offset) => Now += offset;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => Now;

    /// <summary>
    /// Gets the start of the minute after the one a time falls in.
    /// </summary>
    /// <param name="time">The time.</param>
    /// <returns>The start of the next minute, in UTC.</returns>
    private static DateTimeOffset GetNextMinute(DateTimeOffset time) =>
        new(
            time.UtcTicks - time.UtcTicks % TimeSpan.TicksPerMinute + TimeSpan.TicksPerMinute,
            TimeSpan.Zero
        );
}
