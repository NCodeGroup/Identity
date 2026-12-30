// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.GlobalDirectory.Server.RateLimiting;
using NCode.Identity.OpenId.GlobalDirectory.Server.Tokens;
using NCode.Identity.RateLimiting;
using NCode.Jose;
using NCode.Jose.Json;
using NCode.Jwt.Claims;

namespace NCode.Identity.OpenId.GlobalDirectory.Server;

/// <summary>
/// The authentication gate of the directory API. It runs before the route binds its body, validates the bearer access
/// token of a request with <see cref="DirectoryTokenIssuer"/>, which trusts only the tokens that the directory issued
/// itself, for the audience <see cref="GlobalDirectoryProtocol.DirectoryAudience"/>, and requires the scope
/// <see cref="GlobalDirectoryProtocol.DirectoryScope"/>. A request that lacks a valid token with the scope is answered
/// <c>401 Unauthorized</c>, never allowed. A token bound to a key (one that carries a <c>cnf</c> claim) is answered
/// <c>401 Unauthorized</c>, because the directory checks no proof of possession. A request that passes carries a
/// principal whose <c>client_id</c> claim names the calling machine client. Once it has authenticated the client it
/// judges the <c>directory</c> surface's <see cref="RateLimitStages.Authenticated"/> stage with the client as the
/// stage's subject, in the host scope, and answers a client over its limit <c>429 Too Many Requests</c> before the
/// route binds its body; the rate-limit gate the directory's root group adds before this gate has judged the request's
/// address already. A request refused here costs no more than its headers.
/// </summary>
/// <param name="tokenIssuer">The issuer that validates the directory's own access tokens.</param>
/// <param name="rateLimiter">The request rate limiter that judges the authenticated client's limit.</param>
/// <param name="hostScopes">The provider of the host scope the client's limit counts in.</param>
// See ADR-1536, ADR-1520 and ADR-1246.
internal sealed class DirectoryAuthenticationGate(
    DirectoryTokenIssuer tokenIssuer,
    IRequestRateLimiter rateLimiter,
    IHostRateLimitScopeProvider hostScopes
) : IEndpointGate
{
    /// <summary>
    /// The claim type of the machine client that the request authenticates as.
    /// </summary>
    internal const string ClientIdClaimType = JoseClaimNames.Payload.ClientId;

    private const string ScopeClaimType = JoseClaimNames.Payload.Scope;
    private const string AuthenticationType = "DirectoryBearer";
    private const string BearerScheme = "Bearer";

    /// <summary>
    /// Builds the <c>401 Unauthorized</c> problem document of a request that lacks a valid access token with the
    /// directory scope, and sets the <c>WWW-Authenticate: Bearer</c> response header that tells the caller how to
    /// authenticate.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> whose response receives the header.</param>
    /// <returns>The <see cref="ProblemHttpResult"/> that writes the problem document.</returns>
    private static ProblemHttpResult Unauthorized(HttpContext httpContext)
    {
        httpContext.Response.Headers.WWWAuthenticate = BearerScheme;
        return TypedResults.Problem(
            title: "Unauthorized",
            detail: "A valid access token with the directory scope is required.",
            statusCode: StatusCodes.Status401Unauthorized
        );
    }

    /// <summary>
    /// Determines whether the <c>scope</c> claim of an access token grants
    /// <see cref="GlobalDirectoryProtocol.DirectoryScope"/>. The claim is read as a space-delimited string or as an
    /// array of strings, and the scope is compared case-sensitively.
    /// </summary>
    /// <param name="payload">The claims of the validated access token.</param>
    /// <returns>
    /// <c>true</c> when the claim is a string or an array that names the directory scope; otherwise <c>false</c>,
    /// including when the claim is missing or has any other shape.
    /// </returns>
    private static bool HasScope(JsonElement payload)
    {
        var scopes = payload.GetScopes();
        return scopes.Contains(GlobalDirectoryProtocol.DirectoryScope, StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets the issuer that validates the directory's own access tokens.
    /// </summary>
    private DirectoryTokenIssuer TokenIssuer { get; } = tokenIssuer;

    /// <summary>
    /// Gets the request rate limiter that judges the authenticated client's limit.
    /// </summary>
    private IRequestRateLimiter RateLimiter { get; } = rateLimiter;

    /// <summary>
    /// Gets the provider of the host scope that the authenticated client's limit counts in.
    /// </summary>
    private IHostRateLimitScopeProvider HostScopes { get; } = hostScopes;

    /// <inheritdoc />
    public async ValueTask<IResult?> InvokeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        if (!AuthorizationHeader.TryReadToken(httpContext.Request, BearerScheme, out var token))
            return Unauthorized(httpContext);

        var result = await TokenIssuer.ValidateAsync(token, cancellationToken);

        if (!result.IsValid)
            return Unauthorized(httpContext);

        var payload = result.Payload;
        if (
            payload.ValueKind != JsonValueKind.Object
            || !HasScope(payload)
            || !payload.TryGetNonEmptyString(ClientIdClaimType, out var clientId)
        )
        {
            return Unauthorized(httpContext);
        }

        // The directory accepts unbound bearer tokens only: it checks no proof of possession, so a bound token is
        // refused.
        if (payload.TryGetProperty(JoseClaimNames.Payload.Cnf, out _))
            return Unauthorized(httpContext);

        var clientIdClaim = new Claim(ClientIdClaimType, clientId);
        var scopeClaim = new Claim(ScopeClaimType, GlobalDirectoryProtocol.DirectoryScope);
        var identity = new ClaimsIdentity([clientIdClaim, scopeClaim], AuthenticationType);
        var caller = new ClaimsPrincipal(identity);

        var retryAfter = await JudgeCallerAsync(httpContext, caller, cancellationToken);
        if (retryAfter is { } wait)
            return DirectoryRateLimitRefusal.Create(httpContext, wait);

        httpContext.User = caller;

        return null;
    }

    /// <summary>
    /// Judges the <c>directory</c> surface's <see cref="RateLimitStages.Authenticated"/> stage for an authenticated
    /// client, in the surface's host scope.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> of the request.</param>
    /// <param name="caller">The authenticated client, the stage's subject.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>How long the client waits before retrying when a limit refuses it, or <see langword="null"/> when the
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
            Surface = DirectoryRateLimits.Surface,
            Subject = caller,
        };
        var scope = HostScopes.GetScope(DirectoryRateLimits.Surface);
        var decision = await RateLimiter.AcquireAsync(
            RateLimitStages.Authenticated,
            context,
            scope,
            cancellationToken
        );
        return decision.RetryAfter;
    }
}
