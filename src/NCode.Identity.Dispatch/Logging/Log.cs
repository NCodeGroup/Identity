// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace NCode.Identity.Dispatch.Logging;

/// <summary>
/// Provides source-generated, strongly-typed log messages for the <c>NCode.Identity.Dispatch</c> package.
/// </summary>
[ExcludeFromCodeCoverage]
internal static partial class Log
{
    [LoggerMessage(
        EventId = EventIds.JobDropped,
        Level = LogLevel.Warning,
        Message = "The in-process dispatch queue is full; a '{JobKind}' job was dropped. Use a durable dispatcher adapter for at-least-once delivery."
    )]
    internal static partial void JobDropped(this ILogger logger, string jobKind);

    [LoggerMessage(
        EventId = EventIds.JobHandlerFailed,
        Level = LogLevel.Warning,
        Message = "A '{JobKind}' dispatch job failed on attempt {Attempt} of {MaxAttempts}; a retry is scheduled."
    )]
    internal static partial void JobHandlerFailed(
        this ILogger logger,
        string jobKind,
        int attempt,
        int maxAttempts,
        Exception exception
    );

    [LoggerMessage(
        EventId = EventIds.JobAttemptsExhausted,
        Level = LogLevel.Error,
        Message = "A '{JobKind}' dispatch job failed on its final attempt {Attempt} of {MaxAttempts} and was abandoned."
    )]
    internal static partial void JobAttemptsExhausted(
        this ILogger logger,
        string jobKind,
        int attempt,
        int maxAttempts,
        Exception exception
    );

    [LoggerMessage(
        EventId = EventIds.NoJobHandlerRegistered,
        Level = LogLevel.Error,
        Message = "No '{HandlerType}' is registered to execute a '{JobKind}' dispatch job; the job was discarded."
    )]
    internal static partial void NoJobHandlerRegistered(
        this ILogger logger,
        string handlerType,
        string jobKind
    );

    [LoggerMessage(
        EventId = EventIds.OutboxJobFailed,
        Level = LogLevel.Warning,
        Message = "A '{JobKind}' dispatch job failed on attempt {Attempt} of {MaxAttempts}; it is retried after a back-off."
    )]
    internal static partial void OutboxJobFailed(
        this ILogger logger,
        string jobKind,
        int attempt,
        int maxAttempts,
        Exception exception
    );

    [LoggerMessage(
        EventId = EventIds.OutboxJobParked,
        Level = LogLevel.Error,
        Message = "A '{JobKind}' dispatch job failed on attempt {Attempt} of {MaxAttempts} and was parked."
    )]
    internal static partial void OutboxJobParked(
        this ILogger logger,
        string jobKind,
        int attempt,
        int maxAttempts,
        Exception exception
    );

    [LoggerMessage(
        EventId = EventIds.OutboxJobPayloadUnreadable,
        Level = LogLevel.Error,
        Message = "The payload of a '{JobKind}' dispatch job does not unprotect or deserialize; the job was parked."
    )]
    internal static partial void OutboxJobPayloadUnreadable(
        this ILogger logger,
        string jobKind,
        Exception exception
    );

    [LoggerMessage(
        EventId = EventIds.OutboxJobClaimLost,
        Level = LogLevel.Debug,
        Message = "A '{JobKind}' dispatch job was claimed again before its outcome was recorded."
    )]
    internal static partial void OutboxJobClaimLost(this ILogger logger, string jobKind);

    [LoggerMessage(
        EventId = EventIds.OutboxDrainFailed,
        Level = LogLevel.Error,
        Message = "A pass of the dispatch outbox drainer failed; the next pass runs after the poll interval."
    )]
    internal static partial void OutboxDrainFailed(this ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = EventIds.OutboxJobOutcomeNotRecorded,
        Level = LogLevel.Warning,
        Message = "The outcome of a '{JobKind}' dispatch job was not recorded; the job is claimed again once its claim expires."
    )]
    internal static partial void OutboxJobOutcomeNotRecorded(
        this ILogger logger,
        string jobKind,
        Exception exception
    );

    [LoggerMessage(
        EventId = EventIds.OutboxWakeWatchFailed,
        Level = LogLevel.Warning,
        Message = "The watch for dispatch wakes failed; the drainer polls until the watch is opened again."
    )]
    internal static partial void OutboxWakeWatchFailed(this ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = EventIds.OutboxDepartureWatchFailed,
        Level = LogLevel.Warning,
        Message = "The watch for departed dispatch nodes failed; their claims expire on their own until the watch is opened again."
    )]
    internal static partial void OutboxDepartureWatchFailed(
        this ILogger logger,
        Exception exception
    );

    [LoggerMessage(
        EventId = EventIds.OutboxClaimsReleased,
        Level = LogLevel.Information,
        Message = "A dispatch node left the cell and {Count} of its claims were released."
    )]
    internal static partial void OutboxClaimsReleased(this ILogger logger, int count);

    [LoggerMessage(
        EventId = EventIds.OutboxClaimsNotReleased,
        Level = LogLevel.Warning,
        Message = "The claims of a departed dispatch node were not released; they expire on their own."
    )]
    internal static partial void OutboxClaimsNotReleased(this ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = EventIds.OutboxJobDeferred,
        Level = LogLevel.Debug,
        Message = "A '{JobKind}' dispatch job found no permit and is due again after {Delay}."
    )]
    internal static partial void OutboxJobDeferred(
        this ILogger logger,
        string jobKind,
        TimeSpan delay
    );

    [LoggerMessage(
        EventId = EventIds.OutboxPermitUnavailable,
        Level = LogLevel.Warning,
        Message = "The bound on the concurrent '{JobKind}' dispatch jobs of scope '{Scope}' could not be decided."
    )]
    internal static partial void OutboxPermitUnavailable(
        this ILogger logger,
        string jobKind,
        string scope,
        Exception exception
    );

    [LoggerMessage(
        EventId = EventIds.OutboxPermitNotReleased,
        Level = LogLevel.Warning,
        Message = "A permit of a dispatch job was not released; it lasts until this node leaves the cell."
    )]
    internal static partial void OutboxPermitNotReleased(this ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = EventIds.OutboxBacklogSampleFailed,
        Level = LogLevel.Warning,
        Message = "The backlog of the dispatch outbox could not be read; its metrics keep their last values."
    )]
    internal static partial void OutboxBacklogSampleFailed(
        this ILogger logger,
        Exception exception
    );

    [LoggerMessage(
        EventId = EventIds.OutboxDeliveredPruned,
        Level = LogLevel.Information,
        Message = "The prune pass deleted {Count} delivered dispatch jobs older than {Retention}."
    )]
    internal static partial void OutboxDeliveredPruned(
        this ILogger logger,
        int count,
        TimeSpan retention
    );

    [LoggerMessage(
        EventId = EventIds.OutboxPruneFailed,
        Level = LogLevel.Warning,
        Message = "The prune pass of delivered dispatch jobs failed; it runs again at the next interval."
    )]
    internal static partial void OutboxPruneFailed(this ILogger logger, Exception exception);
}
