// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

/// <summary>
/// Forwards every call to an <see cref="ICounterService"/> and counts the reads and the increments it serves, so a
/// test can assert how many round trips a caller made.
/// </summary>
/// <param name="inner">The counter service that serves the calls.</param>
internal sealed class CountingCounterService(ICounterService inner) : ICounterService
{
    private ICounterService Inner { get; } = inner;

    /// <summary>
    /// Gets the number of calls to <see cref="ReadAsync"/>.
    /// </summary>
    public int ReadCount { get; private set; }

    /// <summary>
    /// Gets the number of calls to <see cref="IncrementAsync"/> and <see cref="IncrementBatchAsync"/>.
    /// </summary>
    public int IncrementCallCount { get; private set; }

    /// <inheritdoc />
    public ValueTask<long> ReadAsync(
        CoordinationKey key,
        OperationOptions? options,
        CancellationToken cancellationToken
    )
    {
        ReadCount++;
        return Inner.ReadAsync(key, options, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<long> IncrementAsync(
        CoordinationKey key,
        long amount,
        TimeToLive timeToLive,
        OperationOptions? options,
        CancellationToken cancellationToken
    )
    {
        IncrementCallCount++;
        return Inner.IncrementAsync(key, amount, timeToLive, options, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask ResetAsync(
        CoordinationKey key,
        OperationOptions? options,
        CancellationToken cancellationToken
    ) => Inner.ResetAsync(key, options, cancellationToken);

    /// <inheritdoc />
    public ValueTask<CounterBatchResult> IncrementBatchAsync(
        IReadOnlyList<CounterIncrement> increments,
        OperationOptions? options,
        CancellationToken cancellationToken
    )
    {
        IncrementCallCount++;
        return Inner.IncrementBatchAsync(increments, options, cancellationToken);
    }
}
