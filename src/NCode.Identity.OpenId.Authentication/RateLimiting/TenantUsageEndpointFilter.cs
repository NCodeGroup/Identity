// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Authentication.Usage;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// An endpoint filter, installed once on the OpenID endpoint group, that records the tenant's usage once the endpoint
/// has run: each usage meter that the rate-limit stages admitting the request added to its
/// <see cref="RateLimitRequestState"/>, once, unless a stage refused the request inside the endpoint. A request the
/// rate-limit gate refuses never reaches the endpoint, so it is not recorded either.
/// </summary>
/// <param name="usageRecorder">The recorder of the tenant's usage.</param>
// See ADR-1246 and ADR-1199.
internal sealed class TenantUsageEndpointFilter(ITenantUsageRecorder usageRecorder)
    : IEndpointFilter
{
    /// <summary>
    /// Gets the recorder of the tenant's usage.
    /// </summary>
    private ITenantUsageRecorder UsageRecorder { get; } = usageRecorder;

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next
    )
    {
        var result = await next(context);

        var httpContext = context.HttpContext;

        // The environment gate publishes the context; without it the request never entered the OpenID pipeline.
        var feature = httpContext.Features.Get<IOpenIdContextFeature>();
        if (feature is null)
            return result;

        var state = RateLimitRequestState.Get(httpContext);
        if (state.IsRefused)
            return result;

        var tenant = feature.OpenIdContext.Tenant;
        var teamPath = tenant.Team.Path;
        var tenantId = tenant.TenantId;
        foreach (var meter in state.UsageMeters)
            UsageRecorder.Record(teamPath, tenantId, meter);

        return result;
    }
}
