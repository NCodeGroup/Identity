// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.Endpoints.UserInfo.Commands;
using NCode.Identity.OpenId.Principals;
using NCode.Jose;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Runs the claim shapers of the <see cref="ClaimShapingStages.UserInfo"/> stage over the claims of the UserInfo
/// response, after every other handler has contributed its claims. A failure throws before the response is built, so
/// nothing is disclosed or audited.
/// </summary>
// See ADR-1570 and ADR-1401.
internal sealed class ClaimShapingUserInfoHandler(
    ClaimShapingRunner runner,
    IPrincipalMetadataProvider metadataProvider
) : ICommandHandler<GetUserInfoClaimsCommand>, ISupportMediatorPriority
{
    /// <summary>
    /// Gets the runner that applies the shapers of the user info stage.
    /// </summary>
    private ClaimShapingRunner Runner { get; } = runner;

    /// <summary>
    /// Gets the provider that reads the stored metadata of the subject on demand.
    /// </summary>
    private IPrincipalMetadataProvider MetadataProvider { get; } = metadataProvider;

    /// <inheritdoc />
    public int MediatorPriority => DefaultMediatorPriorities.Low - 100;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        GetUserInfoClaimsCommand command,
        CancellationToken cancellationToken
    )
    {
        var (openIdContext, openIdClient, subjectAuthentication, claims) = command;

        var applying = Runner.GetApplying(ClaimShapingStages.UserInfo, openIdClient);
        if (applying.Count == 0)
            return;

        var principal = subjectAuthentication.Subject;
        var subjectId = subjectAuthentication.PrincipalId;
        var facts = ClaimShapingSubjectFacts.Read(principal);

        // RFC 9068 §2.2.3 carries the granted scopes on the access token as one space-delimited 'scope' claim.
        var scopes = (
            principal.FindFirst(JoseClaimNames.Payload.Scope)?.Value ?? string.Empty
        ).Split(
            OpenIdProtocol.ParameterSeparatorChar,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );

        var @event = new ClaimShapingEvent(
            ClaimShapingStages.UserInfo,
            openIdContext.Tenant.TenantId,
            openIdClient.ClientId,
            grantType: null,
            scopes,
            resources: [],
            requestClaims: null,
            subjectId,
            facts.Acr,
            facts.AuthenticationMethods,
            facts.AuthTime,
            facts.IdentityProvider,
            async ct => await MetadataProvider.GetMetadataAsync(openIdContext, subjectId, ct)
        );

        var api = ClaimShapingApiFactory.Create(claims);

        await Runner.RunAsync(
            ClaimShapingStages.UserInfo,
            applying,
            openIdContext,
            @event,
            api,
            cancellationToken
        );
    }
}
