// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Judges a request to the OpenID protocol endpoints against the rate limits and quotas of a stage, in the tenant's
/// scope: the limits the tenant's settings set, counted in the tenant's keyspace and metered as the tenant's usage.
/// </summary>
// See ADR-1246.
internal interface ITenantRateLimiter
{
    /// <summary>
    /// Judges a stage of the <c>openid</c> surface for a request, as <see cref="IRequestRateLimiter.AcquireAsync"/>
    /// does. A refused request is marked on the request's rate-limit state, so it is not billed as the tenant's usage,
    /// and an admitted request has the usage meters of the stage added to that state, for the
    /// <see cref="TenantUsageEndpointFilter"/> to record once the endpoint has run.
    /// </summary>
    /// <param name="stage">The name of the stage to judge, such as <see cref="RateLimitStages.Request"/> or one of the
    /// <see cref="OpenIdRateLimitStages"/>.</param>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <param name="client">The confidential <see cref="OpenIdClient"/> the request authenticated as, or
    /// <see langword="null"/> for a stage that is judged before a client authenticates.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="RateLimitDecision"/> for the request.</returns>
    ValueTask<RateLimitDecision> AcquireAsync(
        string stage,
        OpenIdContext openIdContext,
        OpenIdClient? client,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Creates the scope a request to a surface that serves a tenant, the <c>openid</c> or the
    /// <c>interactive-authentication</c> surface, is judged in: the tenant's keyspace and limits, its metrics and
    /// refusal log, and the usage meters it adds to the request's rate-limit state.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <param name="client">The confidential <see cref="OpenIdClient"/> the request authenticated as, or
    /// <see langword="null"/> for a stage that is judged before a client authenticates.</param>
    /// <returns>The <see cref="RateLimitScope"/> of the request.</returns>
    RateLimitScope CreateScope(OpenIdContext openIdContext, OpenIdClient? client);
}
