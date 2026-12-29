// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.OpenId.Management.Endpoints;

/// <summary>
/// Creates the problem answers that every management route shares.
/// </summary>
[PublicAPI]
public static class ManagementProblems
{
    private const string BearerScheme = "Bearer";
    private const string DPoPScheme = "DPoP";
    private const string InvalidTokenError = "invalid_token";

    private static string ToChallenge(HttpRequest request, string challengeScheme) =>
        AuthorizationHeader.HasScheme(request, challengeScheme)
            ? $"{challengeScheme} error=\"{InvalidTokenError}\""
            : challengeScheme;

    /// <summary>
    /// Creates the <c>401 Unauthorized</c> problem for a request that carries no valid management access token, and
    /// sets one <c>WWW-Authenticate</c> challenge per scheme the management API accepts, <c>Bearer</c> (RFC 6750 §3)
    /// then <c>DPoP</c> (RFC 9449 §7.1). The challenge of the scheme that the request's <c>Authorization</c> header
    /// used carries <c>error="invalid_token"</c>; a request that carries no credentials gets challenges without an
    /// error code.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> whose response receives the challenges.</param>
    /// <returns>The <see cref="ProblemHttpResult"/> that writes the problem document.</returns>
    public static ProblemHttpResult AuthenticationRequired(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var request = httpContext.Request;
        var bearerChallenge = ToChallenge(request, BearerScheme);
        var dPoPChallenge = ToChallenge(request, DPoPScheme);
        string[] challenges = [bearerChallenge, dPoPChallenge];
        httpContext.Response.Headers.WWWAuthenticate = challenges;

        return TypedResults.Problem(
            detail: "Authentication is required.",
            statusCode: StatusCodes.Status401Unauthorized
        );
    }

    /// <summary>
    /// Creates the <c>404 Not Found</c> problem for a resource that the request names and that does not exist.
    /// </summary>
    public static ProblemHttpResult ResourceNotFound() =>
        TypedResults.Problem(
            detail: "The resource does not exist.",
            statusCode: StatusCodes.Status404NotFound
        );

    /// <summary>
    /// Creates the <c>412 Precondition Failed</c> problem for a change that another request's change of the same
    /// resource beat after this request read it.
    /// </summary>
    public static ProblemHttpResult ResourceChanged() =>
        TypedResults.Problem(
            detail: "The resource was changed by another request after this request read it. Read it again and retry.",
            statusCode: StatusCodes.Status412PreconditionFailed
        );

    /// <summary>
    /// Creates the <c>400 Bad Request</c> problem for a JSON Patch document that cannot be applied to its target.
    /// </summary>
    public static ProblemHttpResult PatchNotApplied() =>
        TypedResults.Problem(
            detail: "The JSON Patch document could not be applied.",
            statusCode: StatusCodes.Status400BadRequest
        );

    /// <summary>
    /// Creates the <c>409 Conflict</c> problem for a change to a tenant's keys while the tenant's keys are fenced as it
    /// moves to or from another cell.
    /// </summary>
    public static ProblemHttpResult TenantKeysFenced() =>
        TypedResults.Problem(
            detail: "The tenant's keys are fenced while it moves.",
            statusCode: StatusCodes.Status409Conflict
        );
}
