// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.RateLimiting.Logging;

/// <summary>
/// Defines the reserved logging event IDs for the <c>NCode.Identity.RateLimiting</c> package.
/// </summary>
/// <remarks>
/// This package reserves the <c>39000</c>–<c>39999</c> band per the logging conventions. Values are append-only: never
/// renumber or reuse a shipped identifier.
/// </remarks>
internal static class EventIds
{
    private const int Base = 39000;

    /// <summary>
    /// Identifies the warning that the rate-limit counter store did not answer, so the limiter admits every request
    /// uncounted until it answers again.
    /// </summary>
    public const int RateLimitStoreUnavailable = Base + 1;

    /// <summary>
    /// Identifies the information message that the rate-limit counter store answers again.
    /// </summary>
    public const int RateLimitStoreRecovered = Base + 2;

    /// <summary>
    /// Identifies the information message that a host scope's rate limit refused a request to a surface that serves no
    /// tenant.
    /// </summary>
    public const int RateLimitExceeded = Base + 3;
}
