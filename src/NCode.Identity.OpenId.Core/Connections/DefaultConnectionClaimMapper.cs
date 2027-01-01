// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Claims;
using NCode.Jose;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Provides the default implementation of <see cref="IConnectionClaimMapper"/>.
/// </summary>
// See ADR-1564.
internal class DefaultConnectionClaimMapper : IConnectionClaimMapper
{
    /// <summary>
    /// Finds the first upstream claim type of a list that the provider asserts.
    /// </summary>
    /// <param name="upstreamClaims">The claims the provider asserted.</param>
    /// <param name="sources">The upstream claim types, in the order the mapping lists them.</param>
    /// <returns>The upstream claim type, or <see langword="null"/> when the provider asserts none of them.</returns>
    private static string? FindAssertedSourceOrDefault(
        ImmutableArray<Claim> upstreamClaims,
        ImmutableArray<string> sources
    ) =>
        sources.FirstOrDefault(source =>
            upstreamClaims.Any(claim => string.Equals(claim.Type, source, StringComparison.Ordinal))
        );

    /// <summary>
    /// Determines whether an address the mapping produced counts as verified.
    /// </summary>
    /// <param name="upstreamIdentity">What the provider asserted, with the mapping of its connection.</param>
    /// <param name="address">The address.</param>
    /// <param name="source">The upstream claim type the address was read from.</param>
    /// <returns><see langword="true"/> when the address counts as verified.</returns>
    private static bool IsVerifiedAddress(
        UpstreamIdentity upstreamIdentity,
        string address,
        string source
    )
    {
        var mapping = upstreamIdentity.ClaimMapping;
        if (
            !EmailDomains.TryGetDomain(address, out var domain)
            || !IsTrustedDomain(mapping.TrustedEmailDomains, domain)
        )
        {
            return false;
        }

        // The provider's email_verified speaks for its own email claim alone, so an address read from another claim is
        // one it asserted nothing about.
        if (!string.Equals(source, JoseClaimNames.Payload.Email, StringComparison.Ordinal))
        {
            return mapping.TrustUnmarkedEmail;
        }

        var assertions = upstreamIdentity
            .Claims.Where(claim =>
                string.Equals(
                    claim.Type,
                    JoseClaimNames.Payload.EmailVerified,
                    StringComparison.Ordinal
                )
            )
            .ToList();

        // An assertion that is not true is final, whatever it says instead.
        return assertions.Count == 0
            ? mapping.TrustUnmarkedEmail
            : assertions.TrueForAll(claim =>
                string.Equals(claim.Value, bool.TrueString, StringComparison.OrdinalIgnoreCase)
            );
    }

    /// <summary>
    /// Determines whether a mapping trusts its provider for a domain.
    /// </summary>
    /// <param name="trustedDomains">The domains the mapping lists.</param>
    /// <param name="domain">The domain of an address, in its comparable form.</param>
    /// <returns><see langword="true"/> when an entry names the domain itself.</returns>
    private static bool IsTrustedDomain(ImmutableArray<string> trustedDomains, string domain) =>
        trustedDomains.Any(trustedDomain =>
            EmailDomains.TryNormalize(trustedDomain, out var normalizedDomain)
            && string.Equals(normalizedDomain, domain, StringComparison.Ordinal)
        );

    /// <inheritdoc />
    public MappedUpstreamClaims Map(UpstreamIdentity upstreamIdentity)
    {
        ArgumentNullException.ThrowIfNull(upstreamIdentity);

        var upstreamClaims = upstreamIdentity.Claims;
        var mappedClaims = new List<Claim>();
        var emailCount = 0;
        var isEmailVerified = false;

        var sourcesByTarget =
            upstreamIdentity.ClaimMapping.Claims ?? upstreamIdentity.DefaultClaims;
        foreach (var (target, sources) in sourcesByTarget)
        {
            var source = FindAssertedSourceOrDefault(upstreamClaims, sources);
            if (source is null)
            {
                continue;
            }

            // A principal finds its claims without regard to case, so 'Email' is the email claim too.
            var isEmail = string.Equals(
                target,
                JoseClaimNames.Payload.Email,
                StringComparison.OrdinalIgnoreCase
            );

            foreach (var upstreamClaim in upstreamClaims)
            {
                if (!string.Equals(upstreamClaim.Type, source, StringComparison.Ordinal))
                {
                    continue;
                }

                var mappedClaim = new Claim(target, upstreamClaim.Value, upstreamClaim.ValueType);
                mappedClaims.Add(mappedClaim);

                if (isEmail)
                {
                    // Of several addresses none is the user's, so only a single one can count as verified.
                    emailCount++;
                    isEmailVerified =
                        emailCount == 1
                        && IsVerifiedAddress(upstreamIdentity, upstreamClaim.Value, source);
                }
            }
        }

        return new MappedUpstreamClaims
        {
            Claims = [.. mappedClaims],
            IsEmailVerified = isEmailVerified,
        };
    }
}
