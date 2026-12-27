// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Errors;
using NCode.Jwt.Claims;

namespace NCode.Identity.OpenId.Settings;

/// <summary>
/// Requires the <c>client_assertion</c> to target only the issuer identifier as its audience (FAPI 2.0 §5.3.2.1),
/// rejecting the token-endpoint URL that OpenID Connect Core §9 otherwise permits.
/// </summary>
internal sealed class IssuerOnlyAssertionAudienceRequirement
    : IClientAuthenticationProfileRequirement
{
    /// <inheritdoc />
    public ValueTask EvaluateAsync(
        ClientAuthenticationProfileContext context,
        CancellationToken cancellationToken
    )
    {
        var issuer = context.OpenIdContext.Tenant.Issuer;
        var audiences = context.AssertionPayload.GetAudiences();

        if (
            audiences.Count == 0
            || audiences.Any(audience => !string.Equals(audience, issuer, StringComparison.Ordinal))
        )
        {
            throw context
                .OpenIdContext.ErrorFactory.InvalidClient()
                .WithDescription(
                    "Under a selected security profile the 'client_assertion' audience must be the issuer identifier."
                )
                .AsException();
        }

        return ValueTask.CompletedTask;
    }
}
