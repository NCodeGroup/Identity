// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Dispatch;

/// <summary>
/// Computes the delay before a failed job attempt is retried: an exponential ceiling, optionally drawn down with full
/// jitter.
/// </summary>
// See ADR-1558.
internal static class DispatchBackoff
{
    /// <summary>
    /// Computes the exponential ceiling of the delay after the given failed attempt: the initial back-off multiplied by
    /// the factor once per earlier attempt, capped at the maximum back-off.
    /// </summary>
    /// <param name="options">The options of the job.</param>
    /// <param name="attempt">The one-based number of the attempt that failed.</param>
    /// <returns>The ceiling of the delay.</returns>
    public static TimeSpan ComputeCeiling(DispatchOptions options, int attempt)
    {
        var factor = Math.Pow(options.BackoffFactor, attempt - 1);
        var ticks = options.InitialBackoff.Ticks * factor;
        if (ticks >= options.MaxBackoff.Ticks)
            return options.MaxBackoff;

        return TimeSpan.FromTicks((long)ticks);
    }

    /// <summary>
    /// Computes a delay drawn uniformly between zero and the exponential ceiling.
    /// </summary>
    /// <param name="options">The options of the job.</param>
    /// <param name="attempt">The one-based number of the attempt that failed.</param>
    /// <param name="random">The source of randomness.</param>
    /// <returns>The delay before the next attempt.</returns>
    public static TimeSpan ComputeFullJitter(DispatchOptions options, int attempt, Random random)
    {
        var ceiling = ComputeCeiling(options, attempt);
        var fraction = random.NextDouble();
        var ticks = (long)(ceiling.Ticks * fraction);
        return TimeSpan.FromTicks(ticks);
    }
}
