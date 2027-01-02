// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// A clock that runs with the system's and that a test moves forward: its time of day and its timestamps both lead the
/// system's by the time the test moved it, so a record that expires by the clock's timestamps, as the in-process
/// coordination store's records do, expires once the test moves the clock past its lifetime. Its timers are the
/// system's, which the host's background work runs on.
/// </summary>
public sealed class OffsetTimeProvider : TimeProvider
{
    private long _offsetTicks;

    /// <summary>
    /// Gets how far the clock leads the system's.
    /// </summary>
    private TimeSpan Offset => TimeSpan.FromTicks(Volatile.Read(ref _offsetTicks));

    /// <summary>
    /// Moves the clock forward.
    /// </summary>
    /// <param name="offset">How far to move it, which is not negative.</param>
    public void Advance(TimeSpan offset)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(offset, TimeSpan.Zero);
        Interlocked.Add(ref _offsetTicks, offset.Ticks);
    }

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;

    /// <inheritdoc />
    public override long TimestampFrequency => System.TimestampFrequency;

    /// <inheritdoc />
    public override long GetTimestamp() =>
        System.GetTimestamp() + (long)(Offset.TotalSeconds * TimestampFrequency);
}
