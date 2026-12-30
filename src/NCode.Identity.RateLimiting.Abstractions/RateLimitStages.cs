// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Defines the names of the stages every surface shares. A stage is an open name: a package that judges a stage of its
/// own names it in the <see cref="RateLimitDescriptor.Stage"/> of its descriptors and passes the same name to
/// <see cref="IRateLimitGate.JudgeAsync"/>, for a stage of an endpoint's surface, or else to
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
    /// The stage judged once the request's caller is known, such as by a surface's own authentication gate, with that
    /// caller as the <see cref="RateLimitContext.Subject"/>, so a limit can count each caller apart.
    /// </summary>
    public const string Authenticated = "authenticated";
}
