// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Text.Json;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Jose;
using NCode.Jose.Json;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Provides the steps that the grants which accept a token an upstream provider issued share to turn the token's
/// verified principal into a subject of this tenant.
/// </summary>
internal static class PresentedSubjects
{
    /// <summary>
    /// Creates the subject of a presented token, with its subject identifier normalized to the principal's identifier
    /// and a claim that names the connection that verified the token.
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
    /// Reads the unverified issuer of a token through the first strategy that can read one. The issuer only selects a
    /// connection and is trusted for nothing else.
    /// </summary>
    /// <param name="strategies">The registered connection strategies.</param>
    /// <param name="token">The encoded token.</param>
    /// <param name="issuer">The issuer when this method returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when a strategy read an issuer; otherwise, <see langword="false"/>.</returns>
    public static bool TryReadUnverifiedIssuer(
        IEnumerable<IConnectionStrategy> strategies,
        string token,
        [NotNullWhen(true)] out string? issuer
    )
    {
        foreach (var strategy in strategies)
        {
            if (
                strategy is IPresentedTokenStrategy presented
                && presented.TryReadIssuer(token, out issuer)
            )
                return true;
        }

        issuer = null;
        return false;
    }

    /// <summary>
    /// Reads when the subject authenticated: the token's authentication time, else its issued-at time, and never later
    /// than the request.
    /// </summary>
    /// <param name="payload">The token's payload.</param>
    /// <param name="createdWhen">When the request was created.</param>
    /// <returns>The authentication time.</returns>
    public static DateTimeOffset ReadAuthTime(JsonElement payload, DateTimeOffset createdWhen)
    {
        DateTimeOffset? authTime = null;
        if (
            payload.TryGetPropertyNumericDate(
                JoseClaimNames.Payload.AuthTime,
                out var authenticatedAt
            )
        )
        {
            authTime = authenticatedAt;
        }
        else if (payload.TryGetPropertyNumericDate(JoseClaimNames.Payload.Iat, out var issuedAt))
        {
            authTime = issuedAt;
        }

        return authTime is { } value && value < createdWhen ? value : createdWhen;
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
