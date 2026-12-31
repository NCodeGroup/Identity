// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace NCode.Identity.Bff.Tests;

/// <summary>
/// Lets each delay that the code under test waits on elapse on a fake clock: the clock moves only once the delay's
/// timer is armed, and by exactly that delay, so it stands still while the code works.
/// </summary>
internal sealed class ArmedDelays
{
    /// <summary>
    /// Gets the wall-clock time the code under test may take to arm a delay or to complete.
    /// </summary>
    public TimeSpan Deadline { get; init; } = TimeSpan.FromSeconds(30);

    private FakeTimeProvider Clock { get; }

    private Channel<TimeSpan> Delays { get; } = Channel.CreateUnbounded<TimeSpan>();

    /// <summary>
    /// Initializes a new instance and has the mock arm each delay's timer on the fake clock.
    /// </summary>
    /// <param name="mockTimeProvider">The strict mock of the clock that the code under test waits on.</param>
    /// <param name="clock">The fake clock that the delays elapse on.</param>
    public ArmedDelays(Mock<TimeProvider> mockTimeProvider, FakeTimeProvider clock)
    {
        Clock = clock;
        mockTimeProvider
            .Setup(x =>
                x.CreateTimer(
                    It.IsAny<TimerCallback>(),
                    It.IsAny<object?>(),
                    It.IsAny<TimeSpan>(),
                    Timeout.InfiniteTimeSpan
                )
            )
            .Returns(
                (TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
                {
                    var timer = Clock.CreateTimer(callback, state, dueTime, period);
                    Assert.True(Delays.Writer.TryWrite(dueTime));
                    return timer;
                }
            )
            .Verifiable();
    }

    /// <summary>
    /// Waits until the code under test has armed its next delay, and leaves the clock where it is.
    /// </summary>
    /// <param name="cancellationToken">The token that cancels the wait.</param>
    /// <returns>The armed delay.</returns>
    public async ValueTask<TimeSpan> WaitForNextAsync(CancellationToken cancellationToken)
    {
        var next = Delays.Reader.ReadAsync(cancellationToken).AsTask();
        return await next.WaitAsync(Deadline, cancellationToken);
    }

    /// <summary>
    /// Waits until the code under test has armed its next delay, then moves the clock by that delay.
    /// </summary>
    /// <param name="cancellationToken">The token that cancels the wait.</param>
    /// <returns>The delay that elapsed.</returns>
    public async ValueTask<TimeSpan> ElapseNextAsync(CancellationToken cancellationToken)
    {
        var delay = await WaitForNextAsync(cancellationToken);
        Clock.Advance(delay);
        return delay;
    }

    /// <summary>
    /// Lets each delay elapse as it is armed, until the call completes.
    /// </summary>
    /// <typeparam name="T">The type of the call's result.</typeparam>
    /// <param name="call">The call that waits on the delays.</param>
    /// <param name="cancellationToken">The token that cancels the wait.</param>
    /// <returns>The call's result.</returns>
    public async ValueTask<T> ElapseUntilCompletedAsync<T>(
        Task<T> call,
        CancellationToken cancellationToken
    )
    {
        var started = Stopwatch.GetTimestamp();
        while (!call.IsCompleted)
        {
            // each armed delay ends the wait below at once, so only the whole call's time ends a poll without end
            if (Stopwatch.GetElapsedTime(started) > Deadline)
                Assert.Fail($"The call did not complete within {Deadline}.");

            var armed = Delays.Reader.WaitToReadAsync(cancellationToken).AsTask();
            await Task.WhenAny(call, armed).WaitAsync(Deadline, cancellationToken);
            if (!call.IsCompleted && Delays.Reader.TryRead(out var delay))
                Clock.Advance(delay);
        }

        return await call;
    }
}
