// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using NCode.Coordination;

namespace NCode.Identity.OpenId.Authentication.Coordination;

/// <summary>
/// Converts an absolute expiry into the <see cref="TimeToLive"/> a coordination primitive takes.
/// </summary>
internal static class CoordinationTimeToLives
{
    /// <summary>
    /// Creates the time to live that lasts from now until an expiry, capped at <see cref="TimeToLive.MaxDuration"/>.
    /// </summary>
    /// <param name="expiresWhen">
    /// The instant the record may be forgotten, which may be <see cref="DateTimeOffset.MaxValue"/>.
    /// </param>
    /// <param name="now">The current instant.</param>
    /// <param name="timeToLive">The time to live, when the expiry is after now.</param>
    /// <returns><see langword="true"/> when the expiry is after now; otherwise, <see langword="false"/>.</returns>
    public static bool TryCreateUntil(
        DateTimeOffset expiresWhen,
        DateTimeOffset now,
        [NotNullWhen(true)] out TimeToLive? timeToLive
    )
    {
        if (expiresWhen <= now)
        {
            timeToLive = null;
            return false;
        }

        var duration = expiresWhen - now;
        if (duration > TimeToLive.MaxDuration)
            duration = TimeToLive.MaxDuration;

        timeToLive = new TimeToLive(duration);
        return true;
    }
}
