// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using JetBrains.Annotations;
using NCode.Coordination;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Gives the request rate limiter what one request's limits depend on: the keyspace its counters lie in, the allowance
/// of each descriptor that applies to it, and an observer of each stage's judgements, such as the one that meters a
/// tenant's usage. A surface creates the scope of each request it judges.
/// </summary>
// See ADR-1246.
[PublicAPI]
public abstract class RateLimitScope
{
    /// <summary>
    /// Gets the keyspace every counter of the request's limits lies within.
    /// </summary>
    public abstract Keyspace Keyspace { get; }

    /// <summary>
    /// Gets the allowance of a descriptor that applies to the request.
    /// </summary>
    /// <param name="descriptor">The descriptor whose partition selector selected a partition for the request.</param>
    /// <returns>The <see cref="RateLimitAllowance"/> of the descriptor, or <see langword="null"/> when the request is
    /// not limited by it.</returns>
    public abstract RateLimitAllowance? GetAllowance(RateLimitDescriptor descriptor);

    /// <summary>
    /// Gets the attributes the scope adds to the measurement of each judged limit of the request, besides the limit's
    /// name and result, such as the environment type of the tenant whose limits it reads. Each value is one of a
    /// bounded set the scope controls, never a value from the request.
    /// </summary>
    /// <returns>The scope's attributes, which are none unless the scope overrides this method.</returns>
    public virtual TagList GetMeasurementTags() => default;

    /// <summary>
    /// Observes the judgements of one stage, once the stage has decided the request.
    /// </summary>
    /// <param name="stage">The name of the stage.</param>
    /// <param name="judgements">The judgement of each descriptor that applies to the request, in the order the stage
    /// judges them.</param>
    /// <param name="decision">The <see cref="RateLimitDecision"/> of the stage.</param>
    public abstract void OnJudged(
        string stage,
        IReadOnlyList<RateLimitJudgement> judgements,
        RateLimitDecision decision
    );
}
