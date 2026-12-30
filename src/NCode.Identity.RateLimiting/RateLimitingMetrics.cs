// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Names the meter through which the rate-limiting library records its instruments, so a host can subscribe to it, for
/// example with OpenTelemetry's <c>AddMeter</c>.
/// </summary>
// See ADR-1197 and ADR-1246.
[PublicAPI]
public static class RateLimitingMetrics
{
    /// <summary>
    /// The name of the meter that records <c>ncode.identity.rate_limiting.requests</c>.
    /// </summary>
    public const string MeterName = "NCode.Identity.RateLimiting";
}
