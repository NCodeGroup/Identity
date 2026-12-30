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

    /// <summary>
    /// Identifies the event that an attempt of a dispatch job the outbox drainer ran failed and the job is retried
    /// after a back-off.
    /// </summary>
    public const int OutboxJobFailed = Base + 5;

    /// <summary>
    /// Identifies the event that the outbox drainer parked a dispatch job after its last attempt.
    /// </summary>
    public const int OutboxJobParked = Base + 6;

    /// <summary>
    /// Identifies the event that the outbox drainer parked a dispatch job whose payload does not unprotect or
    /// deserialize.
    /// </summary>
    public const int OutboxJobPayloadUnreadable = Base + 7;

    /// <summary>
    /// Identifies the event that a dispatch job was claimed again before the outbox drainer recorded its outcome.
    /// </summary>
    public const int OutboxJobClaimLost = Base + 8;

    /// <summary>
    /// Identifies the event that a pass of the outbox drainer failed.
    /// </summary>
    public const int OutboxDrainFailed = Base + 9;

    /// <summary>
    /// Identifies the event that the outcome of a dispatch job the outbox drainer ran was not recorded.
    /// </summary>
    public const int OutboxJobOutcomeNotRecorded = Base + 10;

    /// <summary>
    /// Identifies the event that the outbox drainer's watch for wakes failed and is opened again.
    /// </summary>
    public const int OutboxWakeWatchFailed = Base + 11;

    /// <summary>
    /// Identifies the event that the outbox drainer's watch for departed nodes failed and is opened again.
    /// </summary>
    public const int OutboxDepartureWatchFailed = Base + 12;

    /// <summary>
    /// Identifies the event that the claims of a departed node were released.
    /// </summary>
    public const int OutboxClaimsReleased = Base + 13;

    /// <summary>
    /// Identifies the event that the claims of a departed node were not released and expire on their own.
    /// </summary>
    public const int OutboxClaimsNotReleased = Base + 14;

    /// <summary>
    /// Identifies the event that a dispatch job found no permit and is due again after a delay.
    /// </summary>
    public const int OutboxJobDeferred = Base + 15;

    /// <summary>
    /// Identifies the event that the bound on a dispatch job's concurrent deliveries could not be decided.
    /// </summary>
    public const int OutboxPermitUnavailable = Base + 16;

    /// <summary>
    /// Identifies the event that a dispatch job's permit was not released and lasts until its node leaves.
    /// </summary>
    public const int OutboxPermitNotReleased = Base + 17;

    /// <summary>
    /// Identifies the event that the outbox's backlog could not be read to report it as metrics.
    /// </summary>
    public const int OutboxBacklogSampleFailed = Base + 18;

    /// <summary>
    /// Identifies the event that the prune pass deleted delivered dispatch jobs.
    /// </summary>
    public const int OutboxDeliveredPruned = Base + 19;

    /// <summary>
    /// Identifies the event that the prune pass of delivered dispatch jobs failed and runs again at the next interval.
    /// </summary>
    public const int OutboxPruneFailed = Base + 20;
}
