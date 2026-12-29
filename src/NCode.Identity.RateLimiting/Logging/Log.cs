// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace NCode.Identity.RateLimiting.Logging;

/// <summary>
/// Provides source-generated, strongly-typed log messages for the <c>NCode.Identity.RateLimiting</c> package.
/// </summary>
[ExcludeFromCodeCoverage]
internal static partial class Log
{
    [LoggerMessage(
        EventId = EventIds.RateLimitStoreUnavailable,
        Level = LogLevel.Warning,
        Message = "The rate-limit counter store did not answer while judging the '{Stage}' limits; rate limits and quotas are not enforced, and every request is admitted, until it answers again. It is tried again every {RetryInterval}."
    )]
    internal static partial void RateLimitStoreUnavailable(
        this ILogger logger,
        string stage,
        TimeSpan retryInterval,
        Exception exception
    );

    [LoggerMessage(
        EventId = EventIds.RateLimitStoreRecovered,
        Level = LogLevel.Information,
        Message = "The rate-limit counter store answers again; rate limits and quotas are enforced."
    )]
    internal static partial void RateLimitStoreRecovered(this ILogger logger);

    [LoggerMessage(
        EventId = EventIds.RateLimitExceeded,
        Level = LogLevel.Information,
        Message = "A request to the '{Surface}' surface exceeded its '{Partition}' limit of {Limit} requests per {Window} and was refused."
    )]
    internal static partial void RateLimitExceeded(
        this ILogger logger,
        string surface,
        string partition,
        int limit,
        TimeSpan window
    );
}
