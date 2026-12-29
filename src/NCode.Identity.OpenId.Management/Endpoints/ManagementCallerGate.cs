// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.GlobalDirectory;
using NCode.Identity.OpenId.Management.Authorization;
using NCode.Identity.OpenId.Management.ControlPlane;
using NCode.Identity.OpenId.Management.RateLimiting;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.RateLimiting;
using NCode.Jose;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Management.Endpoints;

/// <summary>
/// The gate of the management <c>/api</c> surface. It runs before a route binds its parameters, materializes the OpenID
/// request environment for the control-plane tenant — the root tenant, or a static strategy's own tenant — whatever
/// tenant the request's host or path addresses, authenticates the management access token of the request with
/// <see cref="IManagementTokenValidator"/>, answers <c>401</c> to a request without a valid one and
/// <c>503 Service Unavailable</c> with a <c>Retry-After</c> while the control plane that validates tokens is
/// unavailable, and publishes the caller. The principal a valid management access token authenticates is set on
/// <see cref="HttpContext.User"/> and as <see cref="IManagementCallerFeature"/>, for the endpoints' resource-based
/// authorization to read, whatever principal an authentication scheme set. Once it has authenticated the caller it
/// judges the <c>api</c> surface's <see cref="RateLimitStages.Authenticated"/> stage with the caller as the stage's
/// subject, in the host scope, and answers a caller over its limit <c>429 Too Many Requests</c> before any further
/// work; the rate-limit gate the root group adds before this gate has judged the request's address already. The gate
/// does <b>not</b> open a tenant scope: control-plane endpoints act on unscoped platform/team/tenant rows, and
/// tenant-bound endpoints open their scope from the route's <c>tenantId</c> via the
/// <see cref="TenantScopeEndpointFilter"/> on the tenant-plane group, so the route's tenant only scopes the data. For
/// an authenticated caller the gate also asks <see cref="IControlPlaneAuthority"/>, once, whether the caller is a
/// client acting for itself and keeps the answer on <see cref="ManagementActorFeature"/>; an unavailable control plane
/// there keeps "not acting client" and does not fail the request. A caller of the cell's own management tenant is
/// judged by the cell's local client resolution instead, which never asks the control plane. A request refused here
/// costs no more than its headers.
/// </summary>
/// <param name="openIdContextFactory">The factory that materializes the control-plane tenant's request
/// environment.</param>
/// <param name="mediator">The mediator the request environment is materialized with.</param>
/// <param name="tokenValidator">The validator of the request's management access token.</param>
/// <param name="controlPlaneAuthority">The control plane that answers whether the caller is an acting client.</param>
/// <param name="clientPrincipalResolver">The cell's resolver of the client a cell-issued caller acts as.</param>
/// <param name="rateLimiter">The request rate limiter that judges the authenticated caller's limit.</param>
/// <param name="hostScopes">The provider of the host scope the caller's limit counts in.</param>
// See ADR-1520, ADR-1044, ADR-1191, ADR-1466 and ADR-1246.
internal sealed class ManagementCallerGate(
    IOpenIdContextFactory openIdContextFactory,
    IMediator mediator,
    IManagementTokenValidator tokenValidator,
    IControlPlaneAuthority controlPlaneAuthority,
    IClientPrincipalResolver clientPrincipalResolver,
    IRequestRateLimiter rateLimiter,
    IHostRateLimitScopeProvider hostScopes
) : IEndpointGate
{
    private IOpenIdContextFactory OpenIdContextFactory { get; } = openIdContextFactory;
    private IMediator Mediator { get; } = mediator;
    private IManagementTokenValidator TokenValidator { get; } = tokenValidator;
    private IControlPlaneAuthority ControlPlaneAuthority { get; } = controlPlaneAuthority;
    private IClientPrincipalResolver ClientPrincipalResolver { get; } = clientPrincipalResolver;

    /// <summary>
    /// Gets the request rate limiter that judges the authenticated caller's limit.
    /// </summary>
    private IRequestRateLimiter RateLimiter { get; } = rateLimiter;

    /// <summary>
    /// Gets the provider of the host scope that the authenticated caller's limit counts in.
    /// </summary>
    private IHostRateLimitScopeProvider HostScopes { get; } = hostScopes;

    /// <inheritdoc />
    public async ValueTask<IResult?> InvokeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        OpenIdContext openIdContext;
        try
        {
            // The factory publishes the context on the request (an IOpenIdContextFeature) for endpoints to retrieve.
            openIdContext = await OpenIdContextFactory.CreateForControlPlaneAsync(
                httpContext,
                Mediator,
                cancellationToken
            );
        }
        catch (HttpResultException exception)
        {
            return exception.HttpResult;
        }

        var validation = await TokenValidator.ValidateAsync(httpContext, cancellationToken);
        if (validation.IsUnavailable)
        {
            var problemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Detail = "The control plane that validates management tokens is unavailable.",
            };
            return RetryAfterProblem.Create(httpContext, validation.RetryAfter, problemDetails);
        }

        if (validation.Principal is not { } caller)
        {
            return ManagementProblems.AuthenticationRequired(httpContext);
        }

        var retryAfter = await JudgeCallerAsync(httpContext, caller, cancellationToken);
        if (retryAfter is { } wait)
        {
            return ManagementRateLimitRefusal.Create(httpContext, wait);
        }

        httpContext.User = caller;
        var callerFeature = new DefaultManagementCallerFeature(caller);
        httpContext.Features.Set<IManagementCallerFeature>(callerFeature);

        var isActingClient = await IsActingClientAsync(openIdContext, caller, cancellationToken);
        var actorFeature = new ManagementActorFeature(isActingClient);
        httpContext.Features.Set(actorFeature);

        return null;
    }

    /// <summary>
    /// Judges the <c>api</c> surface's <see cref="RateLimitStages.Authenticated"/> stage for an authenticated caller,
    /// in the surface's host scope.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> of the request.</param>
    /// <param name="caller">The authenticated caller, the stage's subject.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>How long the caller waits before retrying when a limit refuses it, or <see langword="null"/> when the
    /// stage admits it.</returns>
    private async ValueTask<TimeSpan?> JudgeCallerAsync(
        HttpContext httpContext,
        ClaimsPrincipal caller,
        CancellationToken cancellationToken
    )
    {
        var context = new RateLimitContext
        {
            HttpContext = httpContext,
            Surface = ManagementRateLimits.Surface,
            Subject = caller,
        };
        var scope = HostScopes.GetScope(ManagementRateLimits.Surface);
        var decision = await RateLimiter.AcquireAsync(
            RateLimitStages.Authenticated,
            context,
            scope,
            cancellationToken
        );
        return decision.RetryAfter;
    }

    // Only the control plane can tell whether the subject is the principal of the requesting client, and a client that
    // deletes itself is gone once the change commits, so the answer is resolved here, before the handler runs. When the
    // control plane is unavailable the caller is not an acting client, and the authorization handlers answer their own
    // 503.
    private async ValueTask<bool> IsActingClientAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal caller,
        CancellationToken cancellationToken
    )
    {
        // The cell's own management tenant issued the token, so the cell answers from its own clients.
        if (caller.IsCellIssued)
        {
            var actingClient = await ClientPrincipalResolver.GetActingClientOrDefaultAsync(
                openIdContext,
                caller,
                cancellationToken
            );

            return actingClient is not null;
        }

        var subject = caller.FindFirstValue(JoseClaimNames.Payload.Sub);
        var clientId = caller.FindFirstValue(JoseClaimNames.Payload.ClientId);
        if (string.IsNullOrEmpty(subject) || string.IsNullOrEmpty(clientId))
        {
            return false;
        }

        var request = new ControlPlaneAuthorityRequest { Subject = subject, ClientId = clientId };

        try
        {
            var authority = await ControlPlaneAuthority.GetAsync(request, cancellationToken);

            return authority.IsActingClient;
        }
        catch (DirectoryUnavailableException)
        {
            return false;
        }
    }
}
