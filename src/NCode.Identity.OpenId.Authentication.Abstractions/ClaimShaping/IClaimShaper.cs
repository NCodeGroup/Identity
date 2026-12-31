// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Shapes the claims of an access token, an ID token or the UserInfo response after the server has built them. A shaper
/// reads the event and changes the claims through the <see cref="ClaimShapingContext.Api"/>, which refuses the claim
/// types that bind the token.
/// </summary>
// See ADR-1570.
[PublicAPI]
public interface IClaimShaper
{
    /// <summary>
    /// Shapes the claims of one token or response.
    /// </summary>
    /// <param name="context">The event that describes the token or response and the claims to shape.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the shaper has changed the claims.</returns>
    ValueTask ShapeAsync(ClaimShapingContext context, CancellationToken cancellationToken);
}
