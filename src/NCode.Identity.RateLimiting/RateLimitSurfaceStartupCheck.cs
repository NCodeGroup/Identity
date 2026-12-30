// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Fails startup when an endpoint names a rate-limit surface that no package registers, such as a root endpoint group
/// whose name names no surface and which does not opt out, so the host stops at start instead of failing the endpoint's
/// first request.
/// </summary>
/// <remarks>
/// Endpoints are complete only once the pipeline is built, so the check runs at <see cref="StartedAsync"/>, and a host
/// without endpoint routing has no endpoints to check. Resolving the check builds the surface catalog, so a surface
/// registered twice or under an empty name, or a <see cref="HostRateLimitSurface"/> that names no registered surface,
/// stops the host too. The catalog's refusal of a surface it lacks stays the backstop for an endpoint added after
/// startup.
/// </remarks>
/// <param name="serviceProvider">The application's services, which hold the endpoints of a host that routes
/// them.</param>
/// <param name="surfaces">The catalog of the registered surfaces.</param>
// See ADR-1246 and ADR-1433.
internal sealed class RateLimitSurfaceStartupCheck(
    IServiceProvider serviceProvider,
    IRateLimitSurfaceCatalog surfaces
) : IHostedLifecycleService
{
    /// <summary>
    /// Gets the application's services, which hold the endpoints of a host that routes them.
    /// </summary>
    private IServiceProvider ServiceProvider { get; } = serviceProvider;

    /// <summary>
    /// Gets the catalog of the registered surfaces.
    /// </summary>
    private IRateLimitSurfaceCatalog Surfaces { get; } = surfaces;

    /// <summary>
    /// Finds the endpoints that name a surface no package registers.
    /// </summary>
    /// <param name="endpoints">The endpoints to check.</param>
    /// <param name="surfaces">The catalog of the registered surfaces.</param>
    /// <returns>A message for each such endpoint, or an empty list when every surface an endpoint names is
    /// registered.</returns>
    internal static IReadOnlyList<string> FindFailures(
        IEnumerable<Endpoint> endpoints,
        IRateLimitSurfaceCatalog surfaces
    )
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(surfaces);

        var failures = new List<string>();
        foreach (var endpoint in endpoints)
        {
            if (endpoint.RateLimiting?.Surface is not { } name || surfaces.TryGet(name, out _))
                continue;

            failures.Add(
                $"The endpoint '{endpoint.DisplayName}' names the rate-limit surface '{name}', and no package registers an IRateLimitSurface of that name: register one, or opt the endpoint out with WithoutRateLimiting()."
            );
        }

        return failures;
    }

    /// <inheritdoc />
    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartedAsync(CancellationToken cancellationToken)
    {
        var endpoints = ServiceProvider.GetService<EndpointDataSource>();
        if (endpoints is null)
            return Task.CompletedTask;

        var failures = FindFailures(endpoints.Endpoints, Surfaces);
        if (failures.Count > 0)
        {
            var message = string.Join(" ", failures);
            throw new InvalidOperationException(message);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
