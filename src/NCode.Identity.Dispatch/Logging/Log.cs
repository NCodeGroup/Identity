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
}
