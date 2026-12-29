// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Routing;

namespace NCode.Identity.Registration.AspNetCore;

/// <summary>
/// A convention that the <see cref="IEndpointTreeRouteBuilder"/> applies to every root endpoint group it maps, after
/// the group's own <see cref="IEndpointGroup.ConfigureRoutes"/>, so a package applies a convention to every endpoint
/// group without the group carrying code of its own for it. The group's child groups and endpoints inherit it. Each
/// convention is a registered service, applied in the order of registration.
/// </summary>
// See ADR-1246.
[PublicAPI]
public interface IRootEndpointGroupConvention
{
    /// <summary>
    /// Applies the convention to a root endpoint group.
    /// </summary>
    /// <param name="group">The <see cref="IEndpointGroup"/> being mapped.</param>
    /// <param name="routeGroup">The <see cref="RouteGroupBuilder"/> created for <paramref name="group"/>.</param>
    void Apply(IEndpointGroup group, RouteGroupBuilder routeGroup);
}
