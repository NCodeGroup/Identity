// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// The limit a <see cref="RateLimitScope"/> gives a <see cref="RateLimitDescriptor"/> for a request.
/// </summary>
/// <param name="Limit">The most requests the limit admits in one window.</param>
/// <param name="Overage">The most requests admitted past <paramref name="Limit"/> in one fixed window as billable
/// overage; zero when there is none.</param>
// See ADR-1246.
[PublicAPI]
public readonly record struct RateLimitAllowance(int Limit, int Overage);
