// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;

namespace NCode.Identity.RateLimiting.Tests;

/// <summary>
/// A rate-limit scope of a test that gives every descriptor the same limit in one keyspace.
/// </summary>
/// <param name="keyspace">The keyspace the counters lie within.</param>
/// <param name="limit">The limit of every descriptor.</param>
internal sealed class TestRateLimitScope(Keyspace keyspace, int limit) : RateLimitScope
{
    /// <summary>
    /// Gets the limit of every descriptor.
    /// </summary>
    private int Limit { get; } = limit;

    /// <inheritdoc />
    public override Keyspace Keyspace { get; } = keyspace;

    /// <inheritdoc />
    public override RateLimitAllowance? GetAllowance(RateLimitDescriptor descriptor) =>
        new RateLimitAllowance(Limit, 0);

    /// <inheritdoc />
    public override void OnJudged(
        string stage,
        IReadOnlyList<RateLimitJudgement> judgements,
        RateLimitDecision decision
    ) { }
}
