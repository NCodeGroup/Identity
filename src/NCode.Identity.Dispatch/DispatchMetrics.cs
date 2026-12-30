// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Names the meter through which the outbox drainer records its instruments, so a host can subscribe to it, for example
/// with OpenTelemetry's <c>AddMeter</c>.
/// </summary>
// See ADR-1558.
[PublicAPI]
public static class DispatchMetrics
{
    /// <summary>
    /// The name of the meter that records <c>ncode.identity.dispatch.jobs.pending</c>,
    /// <c>ncode.identity.dispatch.jobs.oldest_pending.age</c>, <c>ncode.identity.dispatch.jobs.parked</c> and
    /// <c>ncode.identity.dispatch.job.attempts</c>.
    /// </summary>
    public const string MeterName = "NCode.Identity.Dispatch";
}
