// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace NCode.Identity.Registration.AspNetCore;

/// <summary>
/// Provides a default implementation of the <see cref="IEndpointTreeRouteBuilder"/> abstraction.
/// </summary>
internal sealed class DefaultEndpointTreeRouteBuilder(
    IEnumerable<IEndpointGroup> endpointGroups,
    IEnumerable<IEndpointProvider> endpointProviders,
    IEnumerable<IRootEndpointGroupConvention> rootGroupConventions
) : IEndpointTreeRouteBuilder
{
    private ImmutableArray<IEndpointGroup> EndpointGroups { get; } = [.. endpointGroups];

    private ImmutableArray<IEndpointProvider> EndpointProviders { get; } = [.. endpointProviders];

    /// <summary>
    /// Gets the conventions applied to every root endpoint group, in the order of registration.
    /// </summary>
    private ImmutableArray<IRootEndpointGroupConvention> RootGroupConventions { get; } =
    [.. rootGroupConventions];

    /// <inheritdoc />
    public void Map(IEndpointRouteBuilder endpoints)
    {
        var serviceProvider = endpoints.ServiceProvider;

        // Each root group owns its subtree: it is materialized, then its endpoints and child groups are mapped into it
        // recursively (both resolved keyed by the group's name). The root conventions follow the group's own, so the
        // group's children and endpoints inherit them.
        foreach (var group in EndpointGroups)
        {
            var routeGroup = MapGroup(group, endpoints, serviceProvider);
            foreach (var convention in RootGroupConventions)
            {
                convention.Apply(group, routeGroup);
            }
        }

        // Ungrouped providers map directly onto the root.
        foreach (var endpointProvider in EndpointProviders)
        {
            endpointProvider.Map(endpoints);
        }
    }

    /// <summary>
    /// Maps a group under its parent, applies the group's own conventions, and maps its endpoints and child groups into
    /// it recursively.
    /// </summary>
    /// <param name="group">The <see cref="IEndpointGroup"/> to map.</param>
    /// <param name="parent">The <see cref="IEndpointRouteBuilder"/> the group is mapped under.</param>
    /// <param name="serviceProvider">The application's <see cref="IServiceProvider"/>.</param>
    /// <returns>The <see cref="RouteGroupBuilder"/> created for the group.</returns>
    private static RouteGroupBuilder MapGroup(
        IEndpointGroup group,
        IEndpointRouteBuilder parent,
        IServiceProvider serviceProvider
    )
    {
        var prefix = group.GetPrefix(serviceProvider);
        var routeGroup = parent.MapGroup(prefix);
        group.ConfigureRoutes(routeGroup);

        foreach (
            var endpointProvider in serviceProvider.GetKeyedServices<IEndpointProvider>(group.Name)
        )
        {
            endpointProvider.Map(routeGroup);
        }

        foreach (var childGroup in serviceProvider.GetKeyedServices<IEndpointGroup>(group.Name))
        {
            MapGroup(childGroup, routeGroup, serviceProvider);
        }

        return routeGroup;
    }
}
