// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Registration.AspNetCore;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The route group for the single-page bundle's content-hashed files. Its prefix is the tenant route, like the
/// interactive surface's group, because the files sit beneath the surface of the tenant whose page loads them, where
/// the page's base resolves their relative URLs. A content-hashed file is the same for every tenant, so unlike the
/// surface's group this one adds no environment gate: serving a file resolves no tenant. The group is not rate limited:
/// it serves the same public files to every caller.
/// </summary>
// See ADR-1193 and ADR-1246.
internal sealed class InteractiveBundleAssetEndpointGroup : IEndpointGroup
{
    /// <summary>
    /// The <see cref="IEndpointGroup.Name"/> of the bundle's asset group.
    /// </summary>
    public const string GroupName = "interactive-bundle-assets";

    /// <inheritdoc />
    public string Name => GroupName;

    /// <inheritdoc />
    public RoutePattern GetPrefix(IServiceProvider serviceProvider) =>
        serviceProvider.GetRequiredService<ITenantResolver>().GetTenantRoute();

    /// <inheritdoc />
    public void ConfigureRoutes(RouteGroupBuilder group) => group.WithoutRateLimiting();

    /// <inheritdoc />
    public void ConfigureServices(IEndpointGroupBuilder builder) =>
        builder.AddEndpoint<InteractiveBundleAssetEndpointHandler>();
}
