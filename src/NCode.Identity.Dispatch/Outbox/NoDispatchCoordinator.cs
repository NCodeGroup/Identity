// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;

namespace NCode.Identity.Dispatch.Outbox;

/// <summary>
/// Provides the <see cref="IDispatchCoordinator"/> of a deployment that coordinates nothing: a claim owner that is
/// unique to this process, no wake and no departure, a permit for every job and every pass. The drainer polls and a
/// claim expires on its own.
/// </summary>
// See ADR-1558.
internal sealed class NoDispatchCoordinator : IDispatchCoordinator
{
    /// <summary>
    /// Creates the owner that names this process's claims: the machine's name and a random suffix, cut to the longest
    /// owner a claim holds.
    /// </summary>
    /// <returns>The owner of this process's claims.</returns>
    private static string CreateOwner()
    {
        var owner = $"{Environment.MachineName}/{Guid.NewGuid():N}";
        return owner.Length <= DispatchJobClaim.MaxOwnerLength
            ? owner
            : owner[..DispatchJobClaim.MaxOwnerLength];
    }

    /// <summary>
    /// Gets the owner that names this process's claims.
    /// </summary>
    private string Owner { get; } = CreateOwner();

    /// <inheritdoc />
    public ValueTask<string> GetClaimOwnerAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(Owner);

    /// <inheritdoc />
    public ValueTask PublishWakeAsync(CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    /// <inheritdoc />
    public async IAsyncEnumerable<DispatchWake> WatchWakesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        yield break;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<string> WatchDeparturesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        yield break;
    }

    /// <inheritdoc />
    public ValueTask<IAsyncDisposable?> TryAcquirePermitAsync(
        DispatchPermitRequest request,
        CancellationToken cancellationToken
    )
    {
        var permit = new DispatchPermits(NullLogger.Instance);
        return ValueTask.FromResult<IAsyncDisposable?>(permit);
    }

    /// <inheritdoc />
    public ValueTask<bool> TryClaimPassAsync(
        string pass,
        TimeSpan interval,
        DateTimeOffset now,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult(true);
}
