// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// A clock that reads the system's time shifted by an offset a test moves forward, so a test reaches the next rate
/// limit window without waiting for it.
/// </summary>
public sealed class ShiftedTimeProvider : TimeProvider
{
    /// <summary>
    /// Gets the offset added to the system's time.
    /// </summary>
    private TimeSpan Offset { get; set; }

    /// <summary>
    /// Moves the clock forward.
    /// </summary>
    /// <param name="offset">How far to move it.</param>
    public void Shift(TimeSpan offset) => Offset += offset;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;
}
