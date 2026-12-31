// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Tokens.Models;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Principals;
using NCode.Jose;
using NCode.Jose.Json;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Provides the handlers that run the registered claim shapers over the payload claims of an access token and of an ID
/// token, after every other handler has contributed its claims.
/// </summary>
// See ADR-1570.
internal static class ClaimShapingTokenHandlers
{
    /// <summary>
    /// Gets the priority of the handlers, which runs them after the default payload handlers.
    /// </summary>
    internal static int Priority => DefaultMediatorPriorities.Low - 100;

    /// <summary>
    /// Runs the claim shapers that apply to a stage and a client over the claims of a token, doing nothing when none
    /// applies.
    /// </summary>
    /// <param name="runner">The runner of the claim shapers.</param>
    /// <param name="metadataProvider">The provider that loads the metadata of the subject's principal on
    /// demand.</param>
    /// <param name="stage">The stage, from the claim shaping stages.</param>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="openIdClient">The client that the token is for.</param>
    /// <param name="tokenContext">The context of the token being issued.</param>
    /// <param name="subjectClaims">The claims of the subject, which the shapers may change.</param>
    /// <param name="payloadClaims">The claims of the token's payload, which the shapers may change.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the shapers have run.</returns>
    internal static async ValueTask ShapeAsync(
        ClaimShapingRunner runner,
        IPrincipalMetadataProvider metadataProvider,
        string stage,
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        SecurityTokenContext tokenContext,
        ICollection<Claim> subjectClaims,
        IDictionary<string, object> payloadClaims,
        CancellationToken cancellationToken
    )
    {
        var applying = runner.GetApplying(stage, openIdClient);
        if (applying.Count == 0)
            return;

        var tokenRequest = tokenContext.TokenRequest;
        var subjectAuthentication = tokenRequest.SubjectAuthentication;

        string? subjectId = null;
        string? acr = null;
        IReadOnlyList<string> amr = [];
        DateTimeOffset? authTime = null;
        string? idp = null;

        if (subjectAuthentication.HasValue)
        {
            var principal = subjectAuthentication.Value.Subject;
            subjectId = subjectAuthentication.Value.PrincipalId;
            acr = principal.FindFirst(JoseClaimNames.Payload.Acr)?.Value;
            amr = principal
                .FindAll(JoseClaimNames.Payload.Amr)
                .Select(claim => claim.Value)
                .ToList();
            idp = principal.FindFirst(JoseClaimNames.Payload.Idp)?.Value;

            var authTimeValue = principal.FindFirst(JoseClaimNames.Payload.AuthTime)?.Value;
            if (DateCoercion.TryParseNumericDate(authTimeValue, out var parsedAuthTime))
            {
                authTime = parsedAuthTime;
            }
        }

        var @event = new ClaimShapingEvent(
            stage,
            openIdContext.Tenant.TenantId,
            openIdClient.ClientId,
            tokenRequest.GrantType,
            tokenRequest.EffectiveScopes,
            tokenRequest.Resources ?? [],
            tokenRequest.RequestClaims,
            subjectId,
            acr,
            amr,
            authTime,
            idp,
            async ct =>
                subjectId is null
                    ? null
                    : await metadataProvider.GetMetadataAsync(openIdContext, subjectId, ct)
        );

        var api = ClaimShapingApiFactory.Create(payloadClaims, subjectClaims);

        await runner.RunAsync(stage, applying, openIdContext, @event, api, cancellationToken);
    }
}
