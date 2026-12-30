// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Dispatch.Outbox;

/// <summary>
/// Names the options that <c>RequireDurableJobDispatcher</c> validates when the host starts, and holds the message of
/// its refusal.
/// </summary>
// See ADR-1558.
internal sealed class DurableJobDispatcherRequirement
{
    /// <summary>
    /// The message of the failure when the composed <see cref="IJobDispatcher"/> is the in-process adapter.
    /// </summary>
    public const string InProcessRefusedMessage =
        "Refusing to start a deployment: the job dispatcher is the in-process adapter, which loses its queued jobs with its process. Compose the outbox dispatcher (AddOutboxJobDispatcher) or another durable IJobDispatcher. A host for local development sets 'LocalDevelopment:Enabled' to true.";
}
