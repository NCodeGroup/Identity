// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using NCode.Coordination;
using NCode.Identity.RateLimiting.Logging;
using NCode.Identity.RateLimiting.Options;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// The <see cref="RateLimitScope"/> of a surface that serves no tenant: its counters lie in the host's keyspace, a
/// limit is the one <see cref="RateLimitingOptions.Limits"/> sets for the descriptor's name or else the descriptor's
/// default limit, it has no overage, and it records no usage. A refusal is logged with the surface's name and never
/// with the partition's value.
/// </summary>
/// <param name="surface">The name of the surface whose requests the scope counts.</param>
/// <param name="keyspace">The host's rate-limit keyspace.</param>
/// <param name="limits">The limits the host sets, by the descriptor's name, which the scope copies.</param>
/// <param name="logger">The logger a refusal is logged with.</param>
// See ADR-1246.
internal sealed class HostRateLimitScope(
    string surface,
    Keyspace keyspace,
    IReadOnlyDictionary<string, int> limits,
    ILogger logger
) : RateLimitScope
{
    /// <summary>
    /// Gets the name of the surface whose requests the scope counts.
    /// </summary>
    public string Surface { get; } = surface;

    /// <summary>
    /// Gets the limits the host sets, by the descriptor's name, as the scope's own copy, so a later change to the
    /// dictionary it was given never moves its limits.
    /// </summary>
    private FrozenDictionary<string, int> Limits { get; } =
        limits.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Gets the logger a refusal is logged with.
    /// </summary>
    private ILogger Logger { get; } = logger;

    /// <inheritdoc />
    public override Keyspace Keyspace { get; } = keyspace;

    /// <inheritdoc />
    public override RateLimitAllowance? GetAllowance(RateLimitDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        if (Limits.TryGetValue(descriptor.Name, out var limit))
            return new RateLimitAllowance(limit, 0);

        return descriptor.DefaultLimit is { } defaultLimit
            ? new RateLimitAllowance(defaultLimit, 0)
            : null;
    }

    /// <inheritdoc />
    public override void OnJudged(
        string stage,
        IReadOnlyList<RateLimitJudgement> judgements,
        RateLimitDecision decision
    )
    {
        ArgumentNullException.ThrowIfNull(judgements);

        foreach (var judgement in judgements)
        {
            if (judgement.Result != RateLimitResults.Rejected)
                continue;

            if (judgement.Allowance is not { } allowance)
                continue;

            var descriptor = judgement.Descriptor;
            Logger.RateLimitExceeded(Surface, descriptor.Name, allowance.Limit, descriptor.Window);
        }
    }
}
