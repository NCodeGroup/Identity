// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.PrincipalResolution;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Provides the steps that the grants which accept a token an upstream provider issued share to turn the token's
/// verified principal into a subject of this tenant.
/// </summary>
internal static class PresentedSubjects
{
    /// <summary>
    /// Creates the subject of a presented token, with its subject identifier normalized to the principal's
    /// identifier and a claim that names the connection that verified the token.
    /// </summary>
    public static ClaimsPrincipal CreateConnectedSubject(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        string principalId
    )
    {
        var connectedSubject = openIdContext.NormalizeSubjectId(principal, principalId);
        var identity = openIdContext.Environment.GetSubjectIdentity(connectedSubject);
        var connectionClaim = new Claim(
            ConnectionClaimTypes.Connection,
            connection.Connection.ConnectionId
        );
        identity.AddClaim(connectionClaim);
        return connectedSubject;
    }

    /// <summary>
    /// Resolves the identifier of the principal that a presented token's subject maps to, through the connection that
    /// verified the token.
    /// </summary>
    public static ValueTask<string> ResolvePrincipalIdAsync(
        IPrincipalResolver principalResolver,
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        string subject,
        string? issuer,
        CancellationToken cancellationToken
    )
    {
        var identity = new ConnectionIdentity
        {
            Connection = connection,
            Subject = subject,
            Issuer = issuer,
            User = principal,
        };
        return principalResolver.ResolvePrincipalIdAsync(
            openIdContext,
            identity,
            cancellationToken
        );
    }
}
