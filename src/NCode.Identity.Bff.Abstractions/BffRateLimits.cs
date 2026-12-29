// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Bff;

/// <summary>
/// Defines the name of the backend for frontend's rate-limit surface and the names of its rate limits, which an
/// operator names in <c>RateLimiting:Limits</c> to set a limit. The surface counts its requests in the host scope, by
/// remote address and, once a session is resolved, by the session's user.
/// </summary>
// See ADR-1246.
[PublicAPI]
public static class BffRateLimits
{
    /// <summary>
    /// The name of the backend for frontend's rate-limit surface, which a host names with <c>WithRateLimiting</c> on an
    /// endpoint it maps beside the BFF's own, such as a controller.
    /// </summary>
    public const string Surface = "bff";

    /// <summary>
    /// The name of the per-minute limit of the requests from one remote address.
    /// </summary>
    public const string Address = "bff_address";

    /// <summary>
    /// The name of the per-minute limit of the requests of one signed-in user, by the issuer and the subject of the
    /// request's session.
    /// </summary>
    public const string User = "bff_user";
}
