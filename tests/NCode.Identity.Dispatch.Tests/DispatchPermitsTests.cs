// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using NCode.Identity.Dispatch.Logging;
using NCode.Identity.Dispatch.Outbox;
using Xunit;

namespace NCode.Identity.Dispatch;

public class DispatchPermitsTests
{
    private sealed class RecordingPermit(Exception? failure = null) : IAsyncDisposable
    {
        public int Disposals { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposals++;
            return failure is null ? ValueTask.CompletedTask : ValueTask.FromException(failure);
        }
    }

    #region DisposeAsync Tests

    [Fact]
    public async Task DisposeAsync_WithSeveralPermits_ReleasesEachOnce()
    {
        var logger = new FakeLogger();
        var permits = new DispatchPermits(logger);
        var first = new RecordingPermit();
        var second = new RecordingPermit();
        permits.Add(first);
        permits.Add(second);

        await permits.DisposeAsync();
        await permits.DisposeAsync();

        Assert.Equal(1, first.Disposals);
        Assert.Equal(1, second.Disposals);
        Assert.Empty(logger.Collector.GetSnapshot());
    }

    [Fact]
    public async Task DisposeAsync_WhenAPermitFailsToRelease_LogsItAndReleasesTheOthers()
    {
        var logger = new FakeLogger();
        var permits = new DispatchPermits(logger);
        var failing = new RecordingPermit(new InvalidOperationException("provider down"));
        var other = new RecordingPermit();
        permits.Add(failing);
        permits.Add(other);

        await permits.DisposeAsync();

        Assert.Equal(1, other.Disposals);
        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(EventIds.OutboxPermitNotReleased, record.Id.Id);
        Assert.Equal(LogLevel.Warning, record.Level);
    }

    #endregion
}
