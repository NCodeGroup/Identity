// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Owns the instruments of the <see cref="RateLimitingMetrics.MeterName"/> meter, created once through the
/// <see cref="IMeterFactory"/> so each service provider has its own; the request rate limiter records through its
/// methods and never touches the meter directly.
/// </summary>
/// <param name="meterFactory">The factory that creates the <see cref="RateLimitingMetrics.MeterName"/> meter.</param>
// See ADR-1197 and ADR-1246.
internal sealed class RateLimitJudgementMetrics(IMeterFactory meterFactory)
{
    internal const string RequestsName = "ncode.identity.rate_limiting.requests";

    internal const string PartitionAttribute = "ncode.identity.rate_limiting.partition";

    internal const string ResultAttribute = "ncode.identity.rate_limiting.result";

    private Counter<long> Requests { get; } =
        meterFactory
            .Create(RateLimitingMetrics.MeterName)
            .CreateCounter<long>(
                RequestsName,
                unit: "{request}",
                description: "The number of requests judged against a rate-limit partition, by partition and result."
            );

    /// <summary>
    /// Records that a request was judged against a registered rate-limit descriptor.
    /// </summary>
    /// <param name="partition">The name of the registered rate-limit descriptor.</param>
    /// <param name="result">The bounded result: <c>admitted</c>, <c>overage</c>, <c>rejected</c>, or
    /// <c>store_unavailable</c>.</param>
    /// <param name="tags">The attributes the request's scope adds, such as the tenant's environment type.</param>
    public void Judged(string partition, string result, TagList tags)
    {
        tags.Add(PartitionAttribute, partition);
        tags.Add(ResultAttribute, result);
        Requests.Add(1, in tags);
    }
}
