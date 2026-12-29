// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;
using NCode.Identity.Registration;

namespace NCode.Identity.AspNetCore;

/// <summary>
/// Maps the liveness and readiness probe endpoints of a host. The liveness probe runs no health check, so a dependency
/// outage never restarts a replica. The readiness probe runs the health checks tagged with
/// <see cref="HealthCheckTags.Readiness"/>.
/// </summary>
// See ADR-1456.
[PublicAPI]
public static class HealthProbeEndpointRouteBuilderExtensions
{
    extension(IEndpointRouteBuilder endpoints)
    {
        /// <summary>
        /// Maps the liveness probe at <see cref="HealthProbeDefaults.LivenessPath"/> and the readiness probe at
        /// <see cref="HealthProbeDefaults.ReadinessPath"/>, neither of which is rate limited.
        /// </summary>
        /// <returns>
        /// The <see cref="RouteGroupBuilder"/> that holds both probes, so the caller can apply a convention, such as
        /// <c>RequireHost</c>, to both.
        /// </returns>
        public RouteGroupBuilder MapHealthProbes()
        {
            ArgumentNullException.ThrowIfNull(endpoints);

            // The probes' callers are the platform's own, and the probes must answer during a flood, so they are not
            // rate limited.
            var group = endpoints.MapGroup(string.Empty).WithoutRateLimiting();

            var livenessOptions = new HealthCheckOptions { Predicate = static _ => false };
            group
                .MapHealthChecks(HealthProbeDefaults.LivenessPath, livenessOptions)
                .WithName(HealthProbeDefaults.LivenessEndpointName);

            var readinessOptions = new HealthCheckOptions
            {
                Predicate = static check => check.Tags.Contains(HealthCheckTags.Readiness),
            };
            group
                .MapHealthChecks(HealthProbeDefaults.ReadinessPath, readinessOptions)
                .WithName(HealthProbeDefaults.ReadinessEndpointName);

            return group;
        }
    }
}
