// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Management.Endpoints.Caller;
using NCode.Identity.OpenId.Management.Endpoints.Capabilities;
using NCode.Identity.OpenId.Management.Endpoints.Cell;
using NCode.Identity.OpenId.Management.Endpoints.Cells;
using NCode.Identity.OpenId.Management.Endpoints.Clients;
using NCode.Identity.OpenId.Management.Endpoints.Dispatch;
using NCode.Identity.OpenId.Management.Endpoints.GlobalDirectory;
using NCode.Identity.OpenId.Management.Endpoints.Platform;
using NCode.Identity.OpenId.Management.Endpoints.Teams;
using NCode.Identity.OpenId.Management.Endpoints.Tenants;
using NCode.Identity.OpenId.Management.OpenApi;
using NCode.Identity.OpenId.Management.RateLimiting;
using NCode.Identity.RateLimiting;
using NCode.Identity.Registration.AspNetCore;

namespace NCode.Identity.OpenId.Management.Endpoints;

/// <summary>
/// The root management route group (<c>/api</c>). It runs the rate-limit gate of its <c>api</c> surface and then
/// <see cref="ManagementCallerGate"/> before every management route binds its parameters, so a request over the address
/// limit is refused before the caller gate materializes the OpenID request environment and authenticates the caller,
/// and <see cref="ManagementFailureEndpointFilter"/> outermost among its filters; it opens no tenant scope. Each
/// control-plane family (capabilities, caller, platform, teams, machine clients, tenant provisioning) opens the
/// control-plane unscoped scope through <see cref="ControlPlaneScopeEndpointFilter"/> on its own route group, and the
/// tenant-plane group opens the route's tenant scope. It declares on every route the <c>409</c> and <c>503</c> problems
/// that its settings and root-key filters answer, and the <c>429</c> problem of its rate limits. It also describes the
/// problem responses that every route shares in the OpenAPI document, and answers a thrown request-binding failure with
/// its status. Its endpoints have confidential bodies, so HTTP logging never writes their request or response bodies.
/// It bounds every route's request body at <see cref="MaxRequestBodyBytes"/>, which a route that needs more, such as
/// the tenant import, raises with a <see cref="RequestSizeLimitAttribute"/> of its own.
/// </summary>
internal sealed class ManagementRootGroup : IEndpointGroup
{
    /// <summary>
    /// The <see cref="IEndpointGroup.Name"/> of the root management group.
    /// </summary>
    public const string GroupName = ManagementEndpointGroups.Root;

    /// <summary>
    /// The largest request body, in bytes, that a management route reads unless the route sets a limit of its own. It
    /// is far above the largest ordinary management document.
    /// </summary>
    internal const long MaxRequestBodyBytes = 1024 * 1024;

    /// <inheritdoc />
    public string Name => GroupName;

    /// <inheritdoc />
    public RoutePattern GetPrefix(IServiceProvider serviceProvider) =>
        RoutePatternFactory.Parse(ManagementApiDefaults.RoutePrefix);

    // See ADR-1483.
    /// <inheritdoc />
    public void ConfigureRoutes(RouteGroupBuilder group)
    {
        // Every management endpoint's body can carry a credential or personal data, so HTTP logging never writes one
        // (ADR-1503).
        var problemResponseTransformer = new ManagementProblemResponseOperationTransformer();
        var requestSizeLimit = new RequestSizeLimitAttribute(MaxRequestBodyBytes);
        // The rate-limit gate runs before the caller gate, so a request over a limit spends no authentication or store
        // work (ADR-1246).
        group
            .WithRateLimiting(ManagementRateLimits.Surface)
            .AddEndpointGate<RouteGroupBuilder, ManagementCallerGate>()
            .AddEndpointFilter<RouteGroupBuilder, ManagementFailureEndpointFilter>()
            .AddEndpointFilter<RouteGroupBuilder, StoreConcurrencyEndpointFilter>()
            .AddEndpointFilter<RouteGroupBuilder, UnreadableSettingsEndpointFilter>()
            .AddEndpointFilter<RouteGroupBuilder, OwnerRootKeyUnavailableEndpointFilter>()
            .WithConfidentialBodies()
            .WithMetadata(requestSizeLimit)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .AddOpenApiOperationTransformer(problemResponseTransformer.TransformAsync);

        ((IEndpointConventionBuilder)group).Add(BindingExceptionEndpointConvention.Apply);
    }

    /// <inheritdoc />
    public void ConfigureServices(IEndpointGroupBuilder builder)
    {
        builder.AddCapabilitiesEndpoint();
        builder.AddCallerEndpoint();
        builder.AddPlatformEndpoint();
        builder.AddEndpoint<CellApiEndpointHandler>();
        builder.AddEndpoint<CellScopeApiEndpointHandler>();
        builder.AddEndpoint<CellAdminApiEndpointHandler>();
        builder.AddEndpoint<DispatchJobApiEndpointHandler>();
        builder.AddEndpoint<GlobalDirectoryApiEndpointHandler>();
        builder.AddTeamEndpoint();
        builder.AddMachineClientEndpoint();
        builder.AddTenantEndpoint();
        builder.AddEndpoint<TenantImportApiEndpointHandler>();
        builder.AddEndpoint<TenantTransferApiEndpointHandler>();
        builder.AddGroup<TenantManagementGroup>();
    }
}
