// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using NCode.Identity.AspNetCore;
using NCode.Identity.Registration.AspNetCore;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// The <see cref="IRootEndpointGroupConvention"/> that limits every root endpoint group by the surface its
/// <see cref="IEndpointGroup.Name"/> names. It adds the rate-limit gate after the group's own gates, so a gate that
/// resolves what the surface counts in, such as the request's tenant, runs first, and it names the surface as the
/// endpoints' first <see cref="IRateLimitingMetadata"/>, so any <c>WithRateLimiting</c> or <c>WithoutRateLimiting()</c>
/// the group, a child group or an endpoint adds wins over it.
/// </summary>
// See ADR-1246.
internal sealed class RateLimitRootEndpointGroupConvention : IRootEndpointGroupConvention
{
    /// <inheritdoc />
    public void Apply(IEndpointGroup group, RouteGroupBuilder routeGroup)
    {
        var metadata = RateLimitingMetadata.ForSurface(group.Name);

        ((IEndpointConventionBuilder)routeGroup).Add(endpointBuilder =>
            endpointBuilder.Metadata.Insert(0, metadata)
        );
        routeGroup.AddEndpointGate<RouteGroupBuilder, DefaultRateLimitGate>();
    }
}
