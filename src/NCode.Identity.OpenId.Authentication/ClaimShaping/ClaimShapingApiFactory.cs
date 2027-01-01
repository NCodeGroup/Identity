// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Creates the <see cref="IClaimShapingApi"/> that the server hands each <see cref="IClaimShaper"/>, so a host can run
/// a shaper outside a request, such as in a unit test, under the rules the server applies.
/// </summary>
// See ADR-1570.
[PublicAPI]
public static class ClaimShapingApiFactory
{
    /// <summary>
    /// Creates an <see cref="IClaimShapingApi"/> that reads and changes the specified claims in place.
    /// </summary>
    /// <param name="payloadClaims">The claims of the token payload or response.</param>
    /// <param name="subjectClaims">The claims of the subject, when there are any.</param>
    /// <returns>The <see cref="IClaimShapingApi"/> over the claims.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="payloadClaims"/> is <see langword="null"/>.</exception>
    public static IClaimShapingApi Create(
        IDictionary<string, object> payloadClaims,
        ICollection<Claim>? subjectClaims = null
    ) => new DefaultClaimShapingApi(payloadClaims, subjectClaims);
}
