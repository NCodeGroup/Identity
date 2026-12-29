// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Defines the results of judging a request against one rate limit, which a <see cref="RateLimitScope"/> observes and
/// the <c>ncode.identity.rate_limiting.result</c> attribute of the rate-limiting metric reports.
/// </summary>
// See ADR-1246.
[PublicAPI]
public static class RateLimitResults
{
    /// <summary>
    /// The request is within the limit.
    /// </summary>
    public const string Admitted = "admitted";

    /// <summary>
    /// The request is past the limit but within its overage allowance, so it is admitted as billable overage.
    /// </summary>
    public const string Overage = "overage";

    /// <summary>
    /// The request is past the limit, and its overage allowance when it has one, so it is refused.
    /// </summary>
    public const string Rejected = "rejected";

    /// <summary>
    /// The counter store did not answer, so the request is admitted without being counted.
    /// </summary>
    public const string StoreUnavailable = "store_unavailable";
}
