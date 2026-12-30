// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Bff;

/// <summary>
/// Defines the names of the backend for frontend's rate-limit surfaces and the names of their rate limits, which an
/// operator names in <c>RateLimiting:Limits</c> to set a limit. Each surface counts its requests in the host scope: the
/// <see cref="Surface"/> surface by remote address and, once a session is resolved, by the session's user, and the
/// <see cref="BackChannelLogoutSurface"/> surface, the provider's logout notifications, by remote address in a limit of
/// its own.
/// </summary>
// See ADR-1246.
[PublicAPI]
public static class BffRateLimits
{
    /// <summary>
    /// The name of the backend for frontend's rate-limit surface, which <see cref="BffApiAttribute"/>,
    /// <see cref="BffPageAttribute"/> and <see cref="BffHubAttribute"/> name for what they mark, and which a host names
    /// with <c>WithRateLimiting</c> on any other endpoint it maps beside the BFF's own, such as a static page.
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

    /// <summary>
    /// The name of the rate-limit surface of the back-channel logout endpoint, which the provider calls server to
    /// server, so that the other requests from the provider's address never refuse a logout notification.
    /// </summary>
    public const string BackChannelLogoutSurface = "bff-backchannel-logout";

    /// <summary>
    /// The name of the per-minute limit of the back-channel logout requests from one remote address.
    /// </summary>
    public const string BackChannelLogout = "bff_backchannel_logout";
}
