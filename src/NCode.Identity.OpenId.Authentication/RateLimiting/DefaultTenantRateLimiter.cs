// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Provides the default <see cref="ITenantRateLimiter"/>: it judges the stage through the request rate limiter with the
/// request's <c>openid</c> context, whose subject is the authenticated client, and a
/// <see cref="TenantRateLimitScope"/>.
/// </summary>
// See ADR-1246.
internal sealed class DefaultTenantRateLimiter(
    IRequestRateLimiter rateLimiter,
    ITenantRateLimitCatalog catalog,
    TenantKeyspaces keyspaces,
    AuthenticationMetrics metrics,
    ILogger<DefaultTenantRateLimiter> logger
) : ITenantRateLimiter
{
    private IRequestRateLimiter RateLimiter { get; } = rateLimiter;

    private ITenantRateLimitCatalog Catalog { get; } = catalog;

    private TenantKeyspaces Keyspaces { get; } = keyspaces;

    private AuthenticationMetrics Metrics { get; } = metrics;

    private ILogger<DefaultTenantRateLimiter> Logger { get; } = logger;

    /// <inheritdoc />
    public ValueTask<RateLimitDecision> AcquireAsync(
        string stage,
        OpenIdContext openIdContext,
        OpenIdClient? client,
        CancellationToken cancellationToken
    )
    {
        var context = new RateLimitContext
        {
            HttpContext = openIdContext.Http,
            Surface = OpenIdRateLimitSurfaces.OpenId,
            Subject = client,
        };
        var scope = CreateScope(openIdContext, client);
        return RateLimiter.AcquireAsync(stage, context, scope, cancellationToken);
    }

    /// <inheritdoc />
    public RateLimitScope CreateScope(OpenIdContext openIdContext, OpenIdClient? client) =>
        new TenantRateLimitScope(openIdContext, client, Catalog, Keyspaces, Metrics, Logger);
}
