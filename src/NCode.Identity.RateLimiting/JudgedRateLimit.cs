// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.RateLimiting;

/// <summary>
/// A <see cref="RateLimitDescriptor"/> that applies to a request and has a limit, with the partition value the request
/// counts in and the allowance its scope gives it.
/// </summary>
/// <param name="Index">The position of the descriptor's <see cref="RateLimitJudgement"/> among the stage's
/// judgements.</param>
/// <param name="Descriptor">The descriptor that applies to the request.</param>
/// <param name="PartitionValue">The partition of the limit that the request counts in.</param>
/// <param name="Limit">The most requests the limit admits in one window.</param>
/// <param name="Overage">The most requests admitted past <paramref name="Limit"/> as overage; zero when there is
/// none.</param>
// See ADR-1246.
internal readonly record struct JudgedRateLimit(
    int Index,
    RateLimitDescriptor Descriptor,
    string PartitionValue,
    int Limit,
    int Overage
);
