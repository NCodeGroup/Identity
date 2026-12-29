// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using NCode.Identity.Registration.AspNetCore;

namespace NCode.Identity.RateLimiting.Tests;

/// <summary>
/// A root endpoint group of a test, with no rate-limiting code of its own unless the test gives it some.
/// </summary>
/// <param name="name">The name of the group.</param>
/// <param name="configureRoutes">The group's own conventions, if any.</param>
internal sealed class TestEndpointGroup(
    string name,
    Action<RouteGroupBuilder>? configureRoutes = null
) : IEndpointGroup
{
    /// <inheritdoc />
    public string Name { get; } = name;

    /// <summary>
    /// Gets the group's own conventions, if any.
    /// </summary>
    private Action<RouteGroupBuilder>? ConfigureRoutesAction { get; } = configureRoutes;

    /// <inheritdoc />
    public RoutePattern GetPrefix(IServiceProvider serviceProvider) =>
        RoutePatternFactory.Parse("/" + Name);

    /// <inheritdoc />
    public void ConfigureRoutes(RouteGroupBuilder group) => ConfigureRoutesAction?.Invoke(group);
}
