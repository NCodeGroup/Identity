// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Authentication.Endpoints;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Settings;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Provides the default <see cref="IRequestRateLimiter"/>: it judges the limits registered for a stage in one batch of
/// increments to the coordination store's <see cref="ICounterService"/>, in the tenant's keyspace, so a limit holds
/// across every node of a deployment; the reads of the previous windows of the sliding limits are separate calls,
/// started together before the batch. A window starts at a multiple of its length counted from the first tick, so a
/// one-day window starts at midnight UTC. A sliding window estimates the request rate over two fixed windows: a request
/// increments the current window's counter after reading the previous window's, and is refused when
/// <c>previous × (1 − elapsed / window) + current</c> exceeds the limit, and told to retry when the estimate would
/// admit one more request. A fixed window counts exactly and may carry an overage: a request past the limit but within
/// the overage is admitted and adds its overage usage meter, and a request past both is refused until the window ends.
/// A counter is incremented before its limit is judged, so a refused request still counts, and the batch stops at the
/// first limit that refuses. A counter store that throws, or does not answer the reads and the batch within
/// <see cref="StoreTimeout"/>, admits the request: the limit protects capacity, so an outage of the store must not
/// refuse every request, nor make every request wait for it. After a failure the store is not called again for
/// <see cref="StoreRetryInterval"/>, so an outage costs one bounded wait per interval per replica rather than one per
/// check; a warning is logged when the store first fails and an information message when it answers again, so an outage
/// is logged once rather than once per request. Every judged limit is counted in
/// <c>ncode.identity.rate_limiting.requests</c> with its result, so the fail-open path is as visible as a refusal.
/// </summary>
// See ADR-1246 and ADR-1198.
internal class DefaultRequestRateLimiter(
    IRateLimitDescriptorCatalog catalog,
    ICounterService counterService,
    TenantKeyspaces keyspaces,
    TimeProvider timeProvider,
    AuthenticationMetrics metrics,
    ILogger<DefaultRequestRateLimiter> logger
) : IRequestRateLimiter
{
    internal const string Purpose = "rate-limit";

    /// <summary>
    /// Gets the longest a counter-store call may take before the request is admitted without it.
    /// </summary>
    internal static TimeSpan StoreTimeout => TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Gets how long the counter store is not called after it fails, before it is tried again.
    /// </summary>
    internal static TimeSpan StoreRetryInterval => TimeSpan.FromSeconds(10);

    private const long BreakerClosed = long.MinValue;

    // The TimeProvider timestamp of the store failure that opened the breaker, or BreakerClosed while the store answers.
    // A monotonic timestamp, so a step of the wall clock cannot hold the breaker open.
    private long _storeFailedTimestamp = BreakerClosed;

    private IRateLimitDescriptorCatalog Catalog { get; } = catalog;

    private ICounterService CounterService { get; } = counterService;

    private TenantKeyspaces Keyspaces { get; } = keyspaces;

    private TimeProvider TimeProvider { get; } = timeProvider;

    private AuthenticationMetrics Metrics { get; } = metrics;

    private ILogger<DefaultRequestRateLimiter> Logger { get; } = logger;

    /// <inheritdoc />
    public async ValueTask<RateLimitDecision> AcquireAsync(
        string stage,
        RateLimitContext context,
        CancellationToken cancellationToken
    )
    {
        var openIdContext = context.OpenIdContext;
        var httpContext = openIdContext.Http;
        var state = RateLimitRequestState.Get(httpContext);
        var isMetered =
            httpContext.GetEndpoint()?.Metadata.GetMetadata<IOpenIdEndpointMeteredMetadata>()
            is not { IsMetered: false };

        // A client's effective settings merge its tenant's, so a context that names a client reads them instead.
        var settings = context.Client?.Settings ?? openIdContext.Tenant.SettingsProvider.Collection;

        // A descriptor whose limit is unset still adds its usage meter: the tenant's usage is metered without a quota.
        var limits = new List<JudgedRateLimit>();
        var usageMeters = new List<string>();
        foreach (var descriptor in Catalog.GetStage(stage))
        {
            if (descriptor.IsMeteredOnly && !isMetered)
                continue;

            var partitionValue = descriptor.PartitionValueSelector(context);
            if (partitionValue is null)
                continue;

            if (descriptor.UsageMeter is { } usageMeter)
                usageMeters.Add(usageMeter);

            if (!settings.TryGetValue(descriptor.LimitKey, out var limit))
                continue;

            var overage =
                descriptor.OverageKey is { } overageKey
                && settings.TryGetValue(overageKey, out var overageLimit)
                    ? overageLimit
                    : 0;

            var judgedLimit = new JudgedRateLimit(descriptor, partitionValue, limit, overage);
            limits.Add(judgedLimit);
        }

        if (limits.Count == 0)
            return Admit(state, usageMeters);

        var environmentType = settings.GetValue(OpenIdSettingKeys.EnvironmentType);
        var tenantId = openIdContext.Tenant.TenantId;
        var now = TimeProvider.GetUtcNow();

        if (!IsStoreAvailable(out var breakerState))
            return AdmitUncounted(state, limits, usageMeters, environmentType);

        IReadOnlyList<CountedRateLimit> counts;
        try
        {
            var keyspace = Keyspaces.ForTenant(tenantId);
            var operation = CountAsync(keyspace, limits, now, cancellationToken);
            counts = await WithStoreTimeoutAsync(operation, cancellationToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException
                || !cancellationToken.IsCancellationRequested
            )
        {
            RecordStoreFailure(tenantId, stage, exception);
            return AdmitUncounted(state, limits, usageMeters, environmentType);
        }

        OnStoreAnswered(breakerState);

        // The store stops after the first limit that refuses, so it answers fewer counts than limits then.
        for (var index = 0; index < counts.Count; index++)
        {
            var judged = limits[index];
            var (result, retryAfter) = Judge(judged, counts[index], now);
            Metrics.RateLimitJudged(judged.Descriptor.Name, result, environmentType);

            if (
                result == AuthenticationMetrics.OverageResult
                && judged.Descriptor.OverageUsageMeter is { } overageUsageMeter
            )
                usageMeters.Add(overageUsageMeter);

            if (retryAfter is not { } wait)
                continue;

            Logger.RateLimitExceeded(
                tenantId,
                judged.Descriptor.Name,
                judged.Limit,
                judged.Descriptor.Window
            );
            state.IsRefused = true;
            return new RateLimitDecision(wait);
        }

        return Admit(state, usageMeters);
    }

    // A call that has already completed, as every call to the in-process store has, is not given a timer. A call that is
    // abandoned has its eventual failure observed, so it is not reported as an unobserved task exception.
    private async ValueTask<T> WithStoreTimeoutAsync<T>(
        ValueTask<T> operation,
        CancellationToken cancellationToken
    )
    {
        if (operation.IsCompleted)
            return await operation;

        var task = operation.AsTask();
        try
        {
            return await task.WaitAsync(StoreTimeout, TimeProvider, cancellationToken);
        }
        catch when (!task.IsCompleted)
        {
            _ = task.ContinueWith(
                static abandoned => _ = abandoned.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted
                    | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
            throw;
        }
    }

    // The breaker state a call begins with is kept, so only an answer to a call made after the breaker opened can close it;
    // an answer to an older call cannot undo a newer failure.
    private bool IsStoreAvailable(out long breakerState)
    {
        breakerState = Interlocked.Read(ref _storeFailedTimestamp);
        return breakerState == BreakerClosed
            || TimeProvider.GetElapsedTime(breakerState) >= StoreRetryInterval;
    }

    // A stage the store could not judge admits the request without counting it, and still records its usage.
    private RateLimitDecision AdmitUncounted(
        RateLimitRequestState state,
        List<JudgedRateLimit> limits,
        List<string> usageMeters,
        string environmentType
    )
    {
        foreach (var judged in limits)
            Metrics.RateLimitJudged(
                judged.Descriptor.Name,
                AuthenticationMetrics.StoreUnavailableResult,
                environmentType
            );

        return Admit(state, usageMeters);
    }

    private static RateLimitDecision Admit(RateLimitRequestState state, List<string> usageMeters)
    {
        // Two registered descriptors, or a stage judged twice, may name one meter, and a request is billed for a
        // meter once.
        foreach (var usageMeter in usageMeters)
        {
            if (!state.UsageMeters.Contains(usageMeter))
                state.UsageMeters.Add(usageMeter);
        }

        return RateLimitDecision.Admitted;
    }

    // Only the failure of a store that was answering logs a warning; a retry that fails again extends the pause quietly,
    // so an outage is logged once per replica rather than once per request.
    private void RecordStoreFailure(string tenantId, string stage, Exception exception)
    {
        var timestamp = TimeProvider.GetTimestamp();
        var previous = Interlocked.Exchange(ref _storeFailedTimestamp, timestamp);
        if (previous == BreakerClosed)
            Logger.RateLimitStoreUnavailable(tenantId, stage, StoreRetryInterval, exception);
    }

    // A store that keeps answering costs no write to the shared field.
    private void OnStoreAnswered(long breakerState)
    {
        if (
            breakerState != BreakerClosed
            && Interlocked.CompareExchange(ref _storeFailedTimestamp, BreakerClosed, breakerState)
                == breakerState
        )
            Logger.RateLimitStoreRecovered();
    }

    // The earliest time one more request would be admitted, assuming no other request arrives meanwhile. Within the
    // current window the previous window's weight decays until previous × (1 − e / W) + current + 1 ≤ limit; when the
    // current window alone is at the limit, its count becomes the next window's previous and decays the same way.
    private static DateTimeOffset GetRetryAt(
        DateTimeOffset windowStart,
        TimeSpan window,
        long current,
        long previous,
        int limit
    )
    {
        var room = limit - current - 1;
        if (room >= 0 && previous > 0)
            return windowStart + window * (1.0 - (double)room / previous);

        var nextWindowStart = windowStart + window;
        var decay = 1.0 - (double)(limit - 1) / current;
        return decay > 0 ? nextWindowStart + window * decay : nextWindowStart;
    }

    private static DateTimeOffset GetWindowStart(DateTimeOffset now, TimeSpan window) =>
        new(now.UtcTicks - now.UtcTicks % window.Ticks, TimeSpan.Zero);

    /// <summary>
    /// Reads the previous windows of the sliding limits, then increments every limit's counter in batches of at most
    /// <see cref="CoordinationLimits.MaxBatchIncrements"/>. The reads are separate store calls from the batches,
    /// started together so they cost one round trip, and a batch that stops at a limit ends the count, as one batch
    /// would.
    /// </summary>
    /// <param name="keyspace">The keyspace of the tenant the request counts in.</param>
    /// <param name="limits">The limits to count, in the order the store judges them.</param>
    /// <param name="now">The time the request is judged at.</param>
    /// <param name="cancellationToken">The token that cancels the store calls.</param>
    /// <returns>One count for each limit the store reached, in order.</returns>
    private async ValueTask<IReadOnlyList<CountedRateLimit>> CountAsync(
        Keyspace keyspace,
        List<JudgedRateLimit> limits,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        var reads = new Task<long>[limits.Count];
        for (var i = 0; i < reads.Length; i++)
            reads[i] = ReadPreviousAsync(keyspace, limits[i], now, cancellationToken).AsTask();

        var previousCounts = await Task.WhenAll(reads);

        var increments = new List<CounterIncrement>(limits.Count);
        for (var i = 0; i < limits.Count; i++)
        {
            var increment = CreateIncrement(keyspace, limits[i], previousCounts[i], now);
            increments.Add(increment);
        }

        var counts = new List<CountedRateLimit>(limits.Count);
        for (
            var start = 0;
            start < increments.Count;
            start += CoordinationLimits.MaxBatchIncrements
        )
        {
            var length = Math.Min(CoordinationLimits.MaxBatchIncrements, increments.Count - start);
            var batch =
                start == 0 && length == increments.Count
                    ? increments
                    : increments.GetRange(start, length);
            var result = await CounterService.IncrementBatchAsync(
                batch,
                options: null,
                cancellationToken
            );
            foreach (var count in result.Counts)
            {
                var index = counts.Count;
                var counted = new CountedRateLimit(
                    count,
                    previousCounts[index],
                    increments[index].Limit
                );
                counts.Add(counted);
            }

            if (result.ExceededIndex is not null)
                break;
        }

        return counts;
    }

    /// <summary>
    /// Reads the count of the previous window of a limit; a fixed window reads nothing, as it counts its own counter
    /// only.
    /// </summary>
    /// <param name="keyspace">The keyspace of the tenant the request counts in.</param>
    /// <param name="judged">The limit to read the previous window of.</param>
    /// <param name="now">The time the request is judged at.</param>
    /// <param name="cancellationToken">The token that cancels the store call.</param>
    /// <returns>The previous window's count, or zero for a fixed window.</returns>
    private ValueTask<long> ReadPreviousAsync(
        Keyspace keyspace,
        JudgedRateLimit judged,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        var descriptor = judged.Descriptor;
        if (!descriptor.IsSliding)
            return ValueTask.FromResult(0L);

        var window = descriptor.Window;
        var windowStart = GetWindowStart(now, window);
        var previousKey = CreateKey(
            keyspace,
            descriptor.Name,
            judged.PartitionValue,
            windowStart - window
        );
        return CounterService.ReadAsync(previousKey, options: null, cancellationToken);
    }

    /// <summary>
    /// Creates the increment of a limit's current window. A fixed window counts its own counter, bounded by the limit
    /// and the overage, and lasts until the window ends. A sliding window keeps its counter for two windows so the next
    /// window can read it as its previous, and is bounded by what the previous window's weighted count leaves of the
    /// limit: a count above previous × weight + count ≤ limit is a count above the floor of limit − previous × weight,
    /// never below zero.
    /// </summary>
    /// <param name="keyspace">The keyspace of the tenant the request counts in.</param>
    /// <param name="judged">The limit to increment.</param>
    /// <param name="previousCount">The previous window's count a sliding limit read; zero for a fixed window.</param>
    /// <param name="now">The time the request is judged at.</param>
    /// <returns>The increment, with its bound in the units of the window's counter.</returns>
    private static CounterIncrement CreateIncrement(
        Keyspace keyspace,
        JudgedRateLimit judged,
        long previousCount,
        DateTimeOffset now
    )
    {
        var descriptor = judged.Descriptor;
        var window = descriptor.Window;
        var windowStart = GetWindowStart(now, window);
        var key = CreateKey(keyspace, descriptor.Name, judged.PartitionValue, windowStart);

        if (!descriptor.IsSliding)
        {
            var fixedTimeToLive = new TimeToLive(windowStart + window - now);
            return new CounterIncrement(
                key,
                amount: 1,
                (long)judged.Limit + judged.Overage,
                fixedTimeToLive
            );
        }

        var previousWeight = 1.0 - (now - windowStart) / window;
        var remaining = Math.Floor(judged.Limit - previousCount * previousWeight);
        var slidingLimit = (long)Math.Max(0.0, remaining);
        var slidingTimeToLive = new TimeToLive(windowStart + window + window - now);
        return new CounterIncrement(key, amount: 1, slidingLimit, slidingTimeToLive);
    }

    private static (string Result, TimeSpan? RetryAfter) Judge(
        JudgedRateLimit judged,
        CountedRateLimit counted,
        DateTimeOffset now
    )
    {
        var descriptor = judged.Descriptor;
        var window = descriptor.Window;
        var windowStart = GetWindowStart(now, window);

        if (descriptor.IsSliding)
        {
            // The store judged the count against the bound the previous window left, so the decision is its decision.
            if (counted.Count <= counted.Bound)
                return (AuthenticationMetrics.AdmittedResult, null);

            var retryAt = GetRetryAt(
                windowStart,
                window,
                counted.Count,
                counted.PreviousCount,
                judged.Limit
            );
            return (AuthenticationMetrics.RejectedResult, retryAt - now);
        }

        if (counted.Count <= judged.Limit)
            return (AuthenticationMetrics.AdmittedResult, null);

        if (counted.Count <= (long)judged.Limit + judged.Overage)
            return (AuthenticationMetrics.OverageResult, null);

        return (AuthenticationMetrics.RejectedResult, windowStart + window - now);
    }

    private static CoordinationKey CreateKey(
        Keyspace keyspace,
        string partition,
        string value,
        DateTimeOffset windowStart
    )
    {
        var windowTicks = windowStart.UtcTicks.ToString(CultureInfo.InvariantCulture);
        return CoordinationKeys.Create(keyspace, Purpose, partition, value, windowTicks);
    }
}
