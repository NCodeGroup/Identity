// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Judges a request against the rate limits and quotas registered for its surface and a named stage. A package that
/// registers <see cref="RateLimitDescriptor"/> instances for a stage of its own judges that stage with the stage's
/// name, through <see cref="IRateLimitGate.JudgeAsync"/> for a stage of an endpoint's surface whose refusal the gate
/// answers, or else by calling <see cref="AcquireAsync"/>. Each call counts the request in every limit it judges, so a
/// refused request still counts.
/// </summary>
// See ADR-1246.
[PublicAPI]
public interface IRequestRateLimiter
{
    /// <summary>
    /// Judges every limit registered for the context's surface and a stage in one counter-store call, in the order of
    /// their descriptors, and stops at the first that refuses the request, so a request one limit refuses is not
    /// counted against the next. The scope observes the stage's judgements once it has decided the request.
    /// </summary>
    /// <param name="stage">The name of the stage to judge, such as one of the <see cref="RateLimitStages"/>.</param>
    /// <param name="context">The <see cref="RateLimitContext"/> of the request.</param>
    /// <param name="scope">The <see cref="RateLimitScope"/> of the request, which gives its keyspace and
    /// limits.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="RateLimitDecision"/> for the request: admitted, or refused until its retry time. A
    /// request admitted past a quota as billable overage is admitted.</returns>
    ValueTask<RateLimitDecision> AcquireAsync(
        string stage,
        RateLimitContext context,
        RateLimitScope scope,
        CancellationToken cancellationToken
    );
}
