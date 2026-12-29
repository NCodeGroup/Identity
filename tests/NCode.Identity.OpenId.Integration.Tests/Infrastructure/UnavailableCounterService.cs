// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// An <see cref="ICounterService"/> whose every call throws, as a counter store that cannot be reached does, so a test
/// can drive a rate limit's store-failure path through the real host.
/// </summary>
public sealed class UnavailableCounterService : ICounterService
{
    /// <summary>
    /// Creates the exception every call throws.
    /// </summary>
    /// <returns>The exception.</returns>
    private static InvalidOperationException CreateException() =>
        new("The counter store is unavailable.");

    /// <inheritdoc />
    public ValueTask<long> ReadAsync(
        CoordinationKey key,
        OperationOptions? options,
        CancellationToken cancellationToken
    ) => ValueTask.FromException<long>(CreateException());

    /// <inheritdoc />
    public ValueTask<long> IncrementAsync(
        CoordinationKey key,
        long amount,
        TimeToLive timeToLive,
        OperationOptions? options,
        CancellationToken cancellationToken
    ) => ValueTask.FromException<long>(CreateException());

    /// <inheritdoc />
    public ValueTask ResetAsync(
        CoordinationKey key,
        OperationOptions? options,
        CancellationToken cancellationToken
    ) => ValueTask.FromException(CreateException());

    /// <inheritdoc />
    public ValueTask<CounterBatchResult> IncrementBatchAsync(
        IReadOnlyList<CounterIncrement> increments,
        OperationOptions? options,
        CancellationToken cancellationToken
    ) => ValueTask.FromException<CounterBatchResult>(CreateException());
}
