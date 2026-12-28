// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Defines the names of the stages every surface shares. A stage is an open name: a package that judges a stage of its
/// own names it in the <see cref="RateLimitDescriptor.Stage"/> of its descriptors and passes the same name to
/// <see cref="IRequestRateLimiter.AcquireAsync"/>.
/// </summary>
// See ADR-1246.
[PublicAPI]
public static class RateLimitStages
{
    /// <summary>
    /// Every request to a surface's endpoints, judged before its endpoint runs.
    /// </summary>
    public const string Request = "request";

    /// <summary>
    /// A request whose caller a surface's own authentication has authenticated, judged with the caller as the
    /// <see cref="RateLimitContext.Subject"/>.
    /// </summary>
    public const string Authenticated = "authenticated";
}
