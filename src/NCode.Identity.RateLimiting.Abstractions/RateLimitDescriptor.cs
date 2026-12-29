// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using JetBrains.Annotations;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Describes a rate limit or a quota: the surfaces whose requests it counts, the stage that judges it, the window it
/// counts in, its default limit, and the partition a request counts in. A package contributes a descriptor through
/// <c>ICollectionDataSource&lt;RateLimitDescriptor&gt;</c>, and the stage it names judges the limit with the
/// descriptors of the same surface and stage in one counter-store call. The <see cref="RateLimitScope"/> of a request
/// gives the keyspace every partition lies within and the limit that applies.
/// </summary>
// See ADR-1246.
[PublicAPI]
public sealed class RateLimitDescriptor
{
    /// <summary>
    /// Gets the name of the limit, which is the partition of its counters, the <c>partition</c> attribute of the
    /// rate-limiting metric, and unique among every registered descriptor.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the names of the surfaces whose requests the limit counts. A descriptor of several surfaces counts their
    /// requests in one counter.
    /// </summary>
    public required ImmutableArray<string> Surfaces { get; init; }

    /// <summary>
    /// Gets the name of the stage that judges the limit, such as one of the <see cref="RateLimitStages"/>. The
    /// descriptors of a stage are judged in <see cref="Order"/>, then <see cref="Name"/>, and the first one that
    /// refuses the request ends the stage.
    /// </summary>
    public required string Stage { get; init; }

    /// <summary>
    /// Gets the position of the limit among the descriptors of its stage; the lowest is judged first. A request that an
    /// earlier limit refuses is not counted against a later one.
    /// </summary>
    public int Order { get; init; }

    /// <summary>
    /// Gets the length of the limit's window. Windows start at multiples of the length counted from the start of
    /// <see cref="DateTimeOffset"/> time, so a window of one day starts at midnight UTC.
    /// </summary>
    public required TimeSpan Window { get; init; }

    /// <summary>
    /// Gets a value indicating whether the window slides. A sliding window estimates the count of the last
    /// <see cref="Window"/> from the current and the previous fixed window. A fixed window counts exactly, so it is the
    /// only kind that may carry an overage allowance.
    /// </summary>
    public bool IsSliding { get; init; }

    /// <summary>
    /// Gets the most requests the limit admits in one window when the request's scope sets no limit of its own, or
    /// <see langword="null"/> when such a request is not limited.
    /// </summary>
    public int? DefaultLimit { get; init; }

    /// <summary>
    /// Gets the function that selects the partition of the limit a request counts in, such as its remote address or its
    /// authenticated caller. It returns <see langword="null"/> when the limit does not apply to the request, and an
    /// empty string when the limit counts every request in one partition.
    /// </summary>
    public required Func<RateLimitContext, string?> PartitionValueSelector { get; init; }
}
