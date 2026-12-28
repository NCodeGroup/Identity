// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// What a stage did with one <see cref="RateLimitDescriptor"/> that applies to a request: the partition the request
/// counts in, the allowance the scope gave it, and the result of judging it.
/// </summary>
/// <param name="Descriptor">The descriptor that applies to the request.</param>
/// <param name="PartitionValue">The partition of the limit that the request counts in.</param>
/// <param name="Allowance">The allowance the scope gave the descriptor; <see langword="null"/> when the scope sets no
/// limit, so the request is not counted against it.</param>
/// <param name="Result">The result of judging the limit, one of the <see cref="RateLimitResults"/>;
/// <see langword="null"/> when the limit is not judged, because it is unlimited or an earlier limit refused the
/// request.</param>
// See ADR-1246.
[PublicAPI]
public readonly record struct RateLimitJudgement(
    RateLimitDescriptor Descriptor,
    string PartitionValue,
    RateLimitAllowance? Allowance,
    string? Result
);
