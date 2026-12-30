// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Dispatch.Logging;

/// <summary>
/// Defines the reserved logging event IDs for the <c>NCode.Identity.Dispatch</c> package.
/// </summary>
/// <remarks>
/// This package reserves the <c>15000</c>–<c>15999</c> band per the logging conventions. Values are append-only: never
/// renumber or reuse a shipped identifier.
/// </remarks>
internal static class EventIds
{
    private const int Base = 15000;

    public const int JobDropped = Base + 1;
    public const int JobHandlerFailed = Base + 2;
    public const int JobAttemptsExhausted = Base + 3;
    public const int NoJobHandlerRegistered = Base + 4;
    public const int OutboxJobFailed = Base + 5;
    public const int OutboxJobParked = Base + 6;
    public const int OutboxJobPayloadUnreadable = Base + 7;
    public const int OutboxJobClaimLost = Base + 8;
    public const int OutboxDrainFailed = Base + 9;

    /// <summary>
    /// Identifies the event that the outcome of a dispatch job the outbox drainer ran was not recorded.
    /// </summary>
    public const int OutboxJobOutcomeNotRecorded = Base + 10;
}
