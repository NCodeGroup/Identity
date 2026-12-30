// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using NCode.Identity.AspNetCore;
using NCode.Identity.Bff.Auditing;
using NCode.Identity.Bff.Endpoints;
using NCode.Identity.Bff.Frontends;
using NCode.Identity.Bff.Responses;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.Bff.Antiforgery;

/// <summary>
/// Applies the BFF request checks before authentication, and answers the BFF's store and token failures. It judges the
/// <c>bff</c> rate-limit surface around them: the limit of the request's address first, so a request that the checks or
/// authorization refuse counts and a request over the limit costs no session read, and, once a guarded endpoint's
/// request passed the checks, the limit of the user its session belongs to. It does the same for the endpoint of a
/// re-executed request, such as an error page, without the caller the earlier run authenticated.
/// </summary>
internal class BffMiddleware(
    RequestDelegate next,
    BffFrontendCatalog frontends,
    BffSessionResolver resolver,
    IAntiforgery antiforgery,
    IBffAuditRecorder recorder
)
{
    /// <summary>
    /// Begins a run of the pipeline for a request, and tells a run that re-executes the request, which an earlier run
    /// of this middleware completed, from a pipeline that authenticates before this middleware runs.
    /// </summary>
    /// <param name="context">The current HTTP context.</param>
    /// <returns>The state of the request, which a re-executed request keeps, its resolved session included.</returns>
    /// <exception cref="InvalidOperationException"><c>UseAuthentication()</c> ran before this middleware in the same
    /// run.</exception>
    private static BffRequestFeature BeginRun(HttpContext context)
    {
        var feature = context.Features.Get<BffRequestFeature>();
        if (feature is { IsRunCompleted: true })
        {
            // The earlier run authenticated its caller for the endpoint it ran, not for the one that runs next.
            context.User = feature.InitialUser;
            feature.IsRunCompleted = false;
            return feature;
        }

        if (context.Features.Get<IAuthenticationFeature>() is not null)
        {
            throw new InvalidOperationException(
                "UseBff() must be called before UseAuthentication()."
            );
        }

        feature = new BffRequestFeature { InitialUser = context.User };
        context.Features.Set(feature);
        return feature;
    }

    private RequestDelegate Next { get; } = next;
    private BffFrontendCatalog Frontends { get; } = frontends;
    private BffSessionResolver Resolver { get; } = resolver;
    private IAntiforgery Antiforgery { get; } = antiforgery;
    private IBffAuditRecorder Recorder { get; } = recorder;

    /// <summary>
    /// Runs the middleware for a request.
    /// </summary>
    /// <param name="context">The current HTTP context.</param>
    /// <param name="rateLimitGate">The rate-limit gate, which the request's services resolve.</param>
    public async Task InvokeAsync(HttpContext context, IRateLimitGate rateLimitGate)
    {
        var feature = BeginRun(context);
        var endpoint = context.GetEndpoint();
        feature.CheckedEndpoint = BffGuardedEndpoints.IsGuarded(endpoint) ? endpoint : null;

        // An endpoint that names another surface is judged by that surface's own gate, and one that opts out by none.
        var isLimited = string.Equals(
            endpoint.RateLimiting?.Surface,
            BffRateLimits.Surface,
            StringComparison.Ordinal
        );

        try
        {
            if (isLimited)
            {
                var addressRefusal = await rateLimitGate.InvokeAsync(
                    context,
                    context.RequestAborted
                );
                if (addressRefusal is not null)
                {
                    await addressRefusal.ExecuteAsync(context);
                    return;
                }
            }

            var refusal = await GetRefusalAsync(context, endpoint, feature, context.RequestAborted);
            if (refusal is { } refused)
            {
                await Recorder.AntiforgeryRejectedAsync(
                    context,
                    refused.Reason,
                    context.RequestAborted
                );

                await BffResponses.WriteProblemAsync(
                    context,
                    refused.StatusCode,
                    refused.Type,
                    refused.Title,
                    context.RequestAborted
                );
                return;
            }

            if (isLimited && feature.CheckedEndpoint is not null)
            {
                var userRefusal = await JudgeUserAsync(
                    context,
                    rateLimitGate,
                    context.RequestAborted
                );
                if (userRefusal is not null)
                {
                    await userRefusal.ExecuteAsync(context);
                    return;
                }
            }

            await Next(context);
        }
        catch (BffStoreUnavailableException) when (!context.Response.HasStarted)
        {
            await BffResponses.WriteProblemAsync(
                context,
                StatusCodes.Status503ServiceUnavailable,
                BffProblemTypes.StoreUnavailable,
                "The BFF session store is unavailable.",
                context.RequestAborted
            );
        }
        catch (BffTokenUnavailableException exception) when (!context.Response.HasStarted)
        {
            await BffResponses.WriteTokenUnavailableAsync(
                context,
                exception.StatusCode,
                context.RequestAborted
            );
        }
        finally
        {
            feature.IsRunCompleted = true;
        }
    }

    /// <summary>
    /// Resolves the session of a guarded endpoint's request, which authentication then reads without another store
    /// call, and judges the <see cref="RateLimitStages.Authenticated"/> stage of the endpoint's surface with the
    /// session's metadata as the stage's subject.
    /// </summary>
    /// <param name="context">The current HTTP context.</param>
    /// <param name="rateLimitGate">The rate-limit gate that judges the stage.</param>
    /// <param name="cancellationToken">The token to cancel the operation.</param>
    /// <returns>The result that answers a refused request, or <see langword="null"/> when the stage admits the request
    /// or the request has no session.</returns>
    private async ValueTask<IResult?> JudgeUserAsync(
        HttpContext context,
        IRateLimitGate rateLimitGate,
        CancellationToken cancellationToken
    )
    {
        var session = await Resolver.ResolveAsync(context, cancellationToken);
        if (session is null)
            return null;

        return await rateLimitGate.JudgeAsync(
            context,
            RateLimitStages.Authenticated,
            session.Metadata,
            cancellationToken
        );
    }

    private async ValueTask<(
        string Reason,
        int StatusCode,
        string Type,
        string Title
    )?> GetRefusalAsync(
        HttpContext context,
        Endpoint? endpoint,
        BffRequestFeature feature,
        CancellationToken cancellationToken
    )
    {
        if (BffGuardedEndpoints.RequiresAntiforgery(endpoint))
        {
            var trustedOrigins = Frontends.Resolve(context)?.Options.TrustedOrigins ?? [];
            var reason = BffRequestGuard.Check(
                context.Request,
                Frontends.Current.Options.Antiforgery,
                trustedOrigins
            );
            if (reason is null)
                return null;

            var (type, title) = reason switch
            {
                BffRequestGuard.AntiforgeryHeaderMissing => (
                    BffProblemTypes.AntiforgeryHeaderMissing,
                    "The anti-forgery header is missing or invalid."
                ),
                _ => (BffProblemTypes.CrossSiteRequest, "Cross-site requests are not allowed."),
            };

            return (reason, StatusCodes.Status403Forbidden, type, title);
        }

        if (BffGuardedEndpoints.IsHub(endpoint))
        {
            var frontend = Frontends.Resolve(context);
            var reason = BffRequestGuard.CheckHub(
                context.Request,
                frontend?.Options.PublicOrigin,
                frontend?.Options.TrustedOrigins ?? []
            );
            if (reason is null)
                return null;

            return (
                reason,
                StatusCodes.Status403Forbidden,
                BffProblemTypes.CrossSiteRequest,
                "Cross-site requests are not allowed."
            );
        }

        if (BffGuardedEndpoints.IsPage(endpoint))
        {
            if (BffRequestGuard.IsSafeMethod(context.Request.Method))
                return null;

            var frontend = Frontends.Resolve(context);
            var reason = BffRequestGuard.CheckFetchMetadata(
                context.Request,
                frontend?.Options.TrustedOrigins ?? []
            );
            if (reason is not null)
            {
                return (
                    reason,
                    StatusCodes.Status403Forbidden,
                    BffProblemTypes.CrossSiteRequest,
                    "Cross-site requests are not allowed."
                );
            }

            // Resolving the session sets the request feature's principal, which the antiforgery token is bound to.
            var session = await Resolver.ResolveAsync(context, cancellationToken);
            var principal = session is null ? null : feature.Principal;

            if (await IsAntiforgeryTokenValidAsync(context, principal, cancellationToken))
                return null;

            return (
                BffRequestGuard.AntiforgeryTokenInvalid,
                StatusCodes.Status403Forbidden,
                BffProblemTypes.AntiforgeryTokenInvalid,
                "The antiforgery token is missing or invalid."
            );
        }

        return null;
    }

    private async ValueTask<bool> IsAntiforgeryTokenValidAsync(
        HttpContext context,
        ClaimsPrincipal? principal,
        CancellationToken cancellationToken
    )
    {
        var original = context.User;
        context.User = principal ?? new ClaimsPrincipal();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await Antiforgery.IsRequestValidAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
        finally
        {
            context.User = original;
        }
    }
}
