// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Sessions;

/// <summary>
/// Creates OpenID Connect Back-Channel Logout notifications: it builds a signed <c>logout_token</c> and the job that
/// sends it, server-to-server, to a relying party's registered <c>backchannel_logout_uri</c>, which the unit of work
/// that ends the session dispatches. The transport is an abstraction because delivery policy (retries, fan-out,
/// out-of-band queuing) is deployment-specific.
/// </summary>
// See ADR-1380 and ADR-1558.
[PublicAPI]
public interface IBackChannelLogoutNotifier
{
    /// <summary>
    /// Creates the job that delivers the notification that a session the specified client participated in has been
    /// terminated, which the caller dispatches in the unit of work that ends the session. The result is
    /// <see langword="null"/> for a client that is not notified: one with no <c>backchannel_logout_uri</c> configured,
    /// or whose registered protection cannot be honored.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> associated with the current request.</param>
    /// <param name="openIdClient">The relying party to notify.</param>
    /// <param name="subjectId">The identifier of the subject being logged out, or <see langword="null"/>.</param>
    /// <param name="sessionId">The opaque session identifier (<c>sid</c>) being terminated, or
    /// <see langword="null"/>.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask{TResult}"/> that represents the asynchronous operation, containing the job, or
    /// <see langword="null"/> when the client is not notified.</returns>
    // See ADR-1558.
    ValueTask<IDispatchJob?> CreateJobAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string? subjectId,
        string? sessionId,
        CancellationToken cancellationToken
    );
}
