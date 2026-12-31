// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;
using Xunit.Sdk;

namespace NCode.Identity.Bff.Tests;

public sealed class ArmedDelaysTests : BaseTests
{
    private static DateTimeOffset Start { get; } = new(2026, 1, 2, 5, 0, 0, TimeSpan.Zero);

    private static TimeSpan Delay { get; } = TimeSpan.FromSeconds(1);

    private Mock<TimeProvider> MockTimeProvider { get; }
    private FakeTimeProvider TimeProvider { get; }

    public ArmedDelaysTests()
    {
        MockTimeProvider = CreateStrictMock<TimeProvider>();
        TimeProvider = new FakeTimeProvider(Start);
    }

    private ArmedDelays SetupDelays() =>
        new(MockTimeProvider, TimeProvider) { Deadline = TimeSpan.FromMilliseconds(250) };

    private void ArmDelay(TimerCallback callback) =>
        MockTimeProvider.Object.CreateTimer(callback, null, Delay, Timeout.InfiniteTimeSpan);

    #region WaitForNextAsync Tests

    [Fact]
    public async Task WaitForNextAsync_WhenNoDelayIsArmed_TimesOut()
    {
        var delays = SetupDelays();
        ArmDelay(_ => { });
        await delays.WaitForNextAsync(CancellationToken.None);

        var next = delays.WaitForNextAsync(CancellationToken.None).AsTask();

        await Assert.ThrowsAsync<TimeoutException>(() => next);
    }

    #endregion

    #region ElapseUntilCompletedAsync Tests

    [Fact]
    public async Task ElapseUntilCompletedAsync_WhenNoDelayIsArmedAndTheCallNeverCompletes_TimesOut()
    {
        var delays = SetupDelays();
        ArmDelay(_ => { });
        await delays.WaitForNextAsync(CancellationToken.None);
        var call = new TaskCompletionSource<bool>().Task;

        var elapse = delays.ElapseUntilCompletedAsync(call, CancellationToken.None).AsTask();

        await Assert.ThrowsAsync<TimeoutException>(() => elapse);
    }

    [Fact]
    public async Task ElapseUntilCompletedAsync_WhenEveryDelayIsFollowedByAnother_FailsAtTheDeadline()
    {
        var delays = SetupDelays();
        // the clock's advance runs the callback, so the next delay is armed before the advance returns
        void Rearm(object? state) => ArmDelay(Rearm);
        ArmDelay(Rearm);
        var call = new TaskCompletionSource<bool>().Task;

        // each delay is armed at once, so the helper never yields its thread until it gives up
        var elapse = Task.Run(() =>
            delays.ElapseUntilCompletedAsync(call, CancellationToken.None).AsTask()
        );
        var bounded = elapse.WaitAsync(TimeSpan.FromSeconds(30));

        var exception = await Assert.ThrowsAsync<FailException>(() => bounded);
        Assert.Contains("did not complete", exception.Message);
    }

    #endregion
}
