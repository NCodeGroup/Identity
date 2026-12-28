// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Carries what a <see cref="RateLimitDescriptor"/> needs to decide whether its limit applies to a request and which
/// partition of the limit the request counts in.
/// </summary>
// See ADR-1246.
[PublicAPI]
public readonly record struct RateLimitContext
{
    /// <summary>
    /// Gets the <see cref="Microsoft.AspNetCore.Http.HttpContext"/> of the request.
    /// </summary>
    public required HttpContext HttpContext { get; init; }

    /// <summary>
    /// Gets the name of the surface whose endpoint the request is for, which selects the descriptors that count it.
    /// </summary>
    public required string Surface { get; init; }

    /// <summary>
    /// Gets the caller the stage has authenticated, such as a confidential client, or <see langword="null"/> for a
    /// stage that is judged before its caller authenticates. The surface that judges the stage gives its type.
    /// </summary>
    public object? Subject { get; init; }
}
