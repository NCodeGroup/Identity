// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// What the store answered for one limit: the count after the increment, the previous window's count a sliding limit
/// read, and the bound the count was judged against.
/// </summary>
/// <param name="Count">The count after the increment.</param>
/// <param name="PreviousCount">The previous window's count a sliding limit read; zero for a fixed window.</param>
/// <param name="Bound">The bound the store judged the count against.</param>
// See ADR-1246.
internal readonly record struct CountedRateLimit(long Count, long PreviousCount, long Bound);
