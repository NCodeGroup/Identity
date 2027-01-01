// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Jose;
using NCode.Jose.Json;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Holds the authentication facts of a subject that every claim shaping stage hands to the shapers.
/// </summary>
/// <param name="Acr">The authentication context class reference, or <see langword="null"/> when there is none.</param>
/// <param name="AuthenticationMethods">The authentication method references, in claim order.</param>
/// <param name="AuthTime">The time of the authentication, or <see langword="null"/> when there is none.</param>
/// <param name="IdentityProvider">The identity provider, or <see langword="null"/> when there is none.</param>
internal readonly record struct ClaimShapingSubjectFacts(
    string? Acr,
    IReadOnlyList<string> AuthenticationMethods,
    DateTimeOffset? AuthTime,
    string? IdentityProvider
)
{
    /// <summary>
    /// Reads the authentication facts from the claims of a subject.
    /// </summary>
    /// <param name="principal">The principal of the subject.</param>
    /// <returns>The facts of the subject.</returns>
    public static ClaimShapingSubjectFacts Read(ClaimsPrincipal principal)
    {
        var acr = principal.FindFirst(JoseClaimNames.Payload.Acr)?.Value;

        var amr = new List<string>();
        foreach (var claim in principal.FindAll(JoseClaimNames.Payload.Amr))
            amr.Add(claim.Value);

        var idp = principal.FindFirst(JoseClaimNames.Payload.Idp)?.Value;

        DateTimeOffset? authTime = null;
        var authTimeValue = principal.FindFirst(JoseClaimNames.Payload.AuthTime)?.Value;
        if (DateCoercion.TryParseNumericDate(authTimeValue, out var parsedAuthTime))
            authTime = parsedAuthTime;

        return new ClaimShapingSubjectFacts(acr, amr, authTime, idp);
    }
}
