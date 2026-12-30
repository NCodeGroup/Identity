// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using NCode.Coordination;

namespace NCode.Identity.Coordination.EndToEnd.Tests.Infrastructure;

/// <summary>
/// Forwards every operation to a provider's membership service and tells when a watch handled its first view, which a
/// test awaits before it makes a change that only a started watch reports.
/// </summary>
/// <param name="inner">The provider's membership service.</param>
public sealed class ObservedMembershipService(IMembershipService inner) : IMembershipService
{
    private IMembershipService Inner { get; } = inner;

    private TaskCompletionSource FirstViewHandledSource { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Gets a task that completes once the consumer of a watch handled the first view and asks for the next one.
    /// </summary>
    public Task FirstViewHandled => FirstViewHandledSource.Task;

    /// <inheritdoc />
    public ValueTask<MembershipJoinStatus> JoinAsync(
        CoordinationKey group,
        Member member,
        OperationOptions? options,
        CancellationToken cancellationToken
    ) => Inner.JoinAsync(group, member, options, cancellationToken);

    /// <inheritdoc />
    public ValueTask LeaveAsync(
        CoordinationKey group,
        SessionId session,
        OperationOptions? options,
        CancellationToken cancellationToken
    ) => Inner.LeaveAsync(group, session, options, cancellationToken);

    /// <inheritdoc />
    public ValueTask<MembershipView> ReadAsync(
        CoordinationKey group,
        OperationOptions? options,
        CancellationToken cancellationToken
    ) => Inner.ReadAsync(group, options, cancellationToken);

    /// <inheritdoc />
    public async IAsyncEnumerable<MembershipView> WatchAsync(
        CoordinationKey group,
        OperationOptions? options,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        var views = Inner.WatchAsync(group, options, cancellationToken);
        await foreach (var view in views.WithCancellation(cancellationToken))
        {
            yield return view;

            // The iterator resumes here only when the consumer asks for the view after this one.
            FirstViewHandledSource.TrySetResult();
        }
    }
}
