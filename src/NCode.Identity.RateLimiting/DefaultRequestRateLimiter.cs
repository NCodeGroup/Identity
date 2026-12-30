// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.RateLimiting.Logging;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides the default <see cref="IRequestRateLimiter"/>: it judges the limits registered for a surface's stage in one
/// batch of increments to the coordination store's <see cref="ICounterService"/>, in the keyspace the request's
/// <see cref="RateLimitScope"/> gives, so a limit holds across every node of a deployment; the reads of the previous
/// windows of the sliding limits are separate calls, started together before the batch. A window starts at a multiple
/// of its length counted from the first tick, so a one-day window starts at midnight UTC. A sliding window estimates
/// the request rate over two fixed windows: a request increments the current window's counter after reading the
/// previous window's, and is refused when <c>previous × (1 − elapsed / window) + current</c> exceeds the limit, and
/// told to retry when the estimate would admit one more request. A fixed window counts exactly and may carry an
/// overage: a request past the limit but within the overage is admitted with the result
/// <see cref="RateLimitResults.Overage"/>, which the request's scope observes and may meter, and a request past both is
/// refused until the window ends. A counter is incremented before its limit is judged, so a refused request still
/// counts, and the batch stops at the first limit that refuses. A counter store that throws, or does not answer the
/// reads and the batch within <see cref="StoreTimeout"/>, admits the request: the limit protects capacity, so an outage
/// of the store must not refuse every request, nor make every request wait for it. After a failure the store is not
/// called again for <see cref="StoreRetryInterval"/>, so an outage costs one bounded wait per interval per replica
/// rather than one per check; a warning is logged when the store first fails and an information message when it answers
/// again, so an outage is logged once rather than once per request. Each judged limit is counted in
/// <c>ncode.identity.rate_limiting.requests</c> by its name and result, with the attributes the request's scope adds,
/// and the scope observes the result of every judged limit, so the fail-open path is as visible as a refusal.
/// </summary>
// See ADR-1246 and ADR-1198.
internal class DefaultRequestRateLimiter(
    IRateLimitDescriptorCatalog catalog,
    ICounterService counterService,
    TimeProvider timeProvider,
    RateLimitJudgementMetrics metrics,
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

    // The TimeProvider timestamp of the store failure that opened the breaker, or BreakerClosed while the store
    // answers. A monotonic timestamp, so a step of the wall clock cannot hold the breaker open.
    private long _storeFailedTimestamp = BreakerClosed;

    private IRateLimitDescriptorCatalog Catalog { get; } = catalog;

    private ICounterService CounterService { get; } = counterService;

    private TimeProvider TimeProvider { get; } = timeProvider;

    private RateLimitJudgementMetrics Metrics { get; } = metrics;

    private ILogger<DefaultRequestRateLimiter> Logger { get; } = logger;

    /// <inheritdoc />
    public async ValueTask<RateLimitDecision> AcquireAsync(
        string stage,
        RateLimitContext context,
        RateLimitScope scope,
        CancellationToken cancellationToken
    )
    {
        // A descriptor without a limit is still observed, so its scope can meter the request without a quota.
        var descriptors = Catalog.GetStage(context.Surface, stage);
        var judgements = new List<RateLimitJudgement>(descriptors.Length);
        var limits = new List<JudgedRateLimit>(descriptors.Length);
        foreach (var descriptor in descriptors)
        {
            var partitionValue = descriptor.PartitionValueSelector(context);
            if (partitionValue is null)
                continue;

            var allowance = scope.GetAllowance(descriptor);
            var judgement = new RateLimitJudgement(descriptor, partitionValue, allowance, null);
            judgements.Add(judgement);

            if (allowance is not { } limitedAllowance)
                continue;

            var judgedLimit = new JudgedRateLimit(
                judgements.Count - 1,
                descriptor,
                partitionValue,
                limitedAllowance.Limit,
                limitedAllowance.Overage
            );
            limits.Add(judgedLimit);
        }

        if (limits.Count == 0)
            return Decide(scope, stage, judgements, RateLimitDecision.Admitted);

        var keyspace = scope.Keyspace;
        var now = TimeProvider.GetUtcNow();

        if (!IsStoreAvailable(out var breakerState))
            return AdmitUncounted(scope, stage, judgements, limits);

        IReadOnlyList<CountedRateLimit> counts;
        try
        {
            var operation = CountAsync(keyspace, limits, now, cancellationToken);
            counts = await WithStoreTimeoutAsync(operation, cancellationToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException
                || !cancellationToken.IsCancellationRequested
            )
        {
            RecordStoreFailure(stage, exception);
            return AdmitUncounted(scope, stage, judgements, limits);
        }

        OnStoreAnswered(breakerState);

        // The store stops after the first limit that refuses, so it answers fewer counts than limits then.
        for (var index = 0; index < counts.Count; index++)
        {
            var judged = limits[index];
            var (result, retryAfter) = Judge(judged, counts[index], now);
            judgements[judged.Index] = judgements[judged.Index] with { Result = result };

            if (retryAfter is not { } wait)
                continue;

            var refusal = new RateLimitDecision(wait);
            return Decide(scope, stage, judgements, refusal);
        }

        return Decide(scope, stage, judgements, RateLimitDecision.Admitted);
    }

    /// <summary>
    /// Counts a stage's judgements, hands them and the decision to the request's scope to observe, then returns the
    /// decision.
    /// </summary>
    /// <param name="scope">The <see cref="RateLimitScope"/> of the request.</param>
    /// <param name="stage">The name of the stage.</param>
    /// <param name="judgements">The judgement of each descriptor that applies to the request, in the order the stage
    /// judges them.</param>
    /// <param name="decision">The <see cref="RateLimitDecision"/> of the stage.</param>
    /// <returns>The <paramref name="decision"/>.</returns>
    private RateLimitDecision Decide(
        RateLimitScope scope,
        string stage,
        IReadOnlyList<RateLimitJudgement> judgements,
        RateLimitDecision decision
    )
    {
        RecordJudgements(scope, judgements);
        scope.OnJudged(stage, judgements, decision);
        return decision;
    }

    /// <summary>
    /// Counts each judged limit of a stage in <c>ncode.identity.rate_limiting.requests</c>, with the attributes the
    /// request's scope adds, which the scope gives once for the stage; a judgement without a result, of a descriptor
    /// the scope gave no allowance, is not counted.
    /// </summary>
    /// <param name="scope">The <see cref="RateLimitScope"/> of the request.</param>
    /// <param name="judgements">The judgements of the stage.</param>
    private void RecordJudgements(
        RateLimitScope scope,
        IReadOnlyList<RateLimitJudgement> judgements
    )
    {
        TagList? tags = null;
        foreach (var judgement in judgements)
        {
            if (judgement.Result is not { } result)
                continue;

            tags ??= scope.GetMeasurementTags();
            Metrics.Judged(judgement.Descriptor.Name, result, tags.Value);
        }
    }

    // A call that has already completed, as every call to the in-process store has, is not given a timer. A call that
    // is abandoned has its eventual failure observed, so it is not reported as an unobserved task exception.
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

    // The breaker state a call begins with is kept, so only an answer to a call made after the breaker opened can close
    // it; an answer to an older call cannot undo a newer failure.
    private bool IsStoreAvailable(out long breakerState)
    {
        breakerState = Interlocked.Read(ref _storeFailedTimestamp);
        return breakerState == BreakerClosed
            || TimeProvider.GetElapsedTime(breakerState) >= StoreRetryInterval;
    }

    /// <summary>
    /// Admits a request whose stage the store could not judge, without counting any of its limits: the judgement of
    /// each limit is given the result <see cref="RateLimitResults.StoreUnavailable"/>.
    /// </summary>
    /// <param name="scope">The <see cref="RateLimitScope"/> of the request.</param>
    /// <param name="stage">The name of the stage.</param>
    /// <param name="judgements">The judgement of each descriptor that applies to the request, which this method updates
    /// for each of the <paramref name="limits"/>.</param>
    /// <param name="limits">The limits of the stage that the scope gave an allowance.</param>
    /// <returns><see cref="RateLimitDecision.Admitted"/>.</returns>
    private RateLimitDecision AdmitUncounted(
        RateLimitScope scope,
        string stage,
        List<RateLimitJudgement> judgements,
        List<JudgedRateLimit> limits
    )
    {
        foreach (var judged in limits)
        {
            judgements[judged.Index] = judgements[judged.Index] with
            {
                Result = RateLimitResults.StoreUnavailable,
            };
        }

        return Decide(scope, stage, judgements, RateLimitDecision.Admitted);
    }

    /// <summary>
    /// Opens the breaker for <see cref="StoreRetryInterval"/> from now. Only the failure of a store that was answering
    /// logs a warning; a retry that fails again extends the pause quietly, so an outage is logged once per replica
    /// rather than once per request.
    /// </summary>
    /// <param name="stage">The name of the stage whose store call failed.</param>
    /// <param name="exception">The exception the store call failed with.</param>
    private void RecordStoreFailure(string stage, Exception exception)
    {
        var timestamp = TimeProvider.GetTimestamp();
        var previous = Interlocked.Exchange(ref _storeFailedTimestamp, timestamp);
        if (previous == BreakerClosed)
            Logger.RateLimitStoreUnavailable(stage, StoreRetryInterval, exception);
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
    /// <param name="keyspace">The keyspace the request's scope counts it in.</param>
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
    /// <param name="keyspace">The keyspace the request's scope counts it in.</param>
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
    /// <param name="keyspace">The keyspace the request's scope counts it in.</param>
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
                return (RateLimitResults.Admitted, null);

            var retryAt = GetRetryAt(
                windowStart,
                window,
                counted.Count,
                counted.PreviousCount,
                judged.Limit
            );
            return (RateLimitResults.Rejected, retryAt - now);
        }

        if (counted.Count <= judged.Limit)
            return (RateLimitResults.Admitted, null);

        if (counted.Count <= (long)judged.Limit + judged.Overage)
            return (RateLimitResults.Overage, null);

        return (RateLimitResults.Rejected, windowStart + window - now);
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
