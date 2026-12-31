// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.PrincipalResolution;

/// <summary>
/// Provides the default implementation of <see cref="IFederatedIdentityLinkingPolicy"/>: a new identity whose verified
/// join key (an email address) matches identities of exactly one principal is attached to that principal; otherwise a
/// new principal is provisioned. The kind of a join key is the name of the claim it is read from, so connections that
/// join on different claims never match each other's keys. Two already-established principals are never merged
/// automatically. The join/verified claim names and linking knobs are settings of the connection the identity signs in
/// through.
/// </summary>
// See ADR-1035.
internal class DefaultFederatedIdentityLinkingPolicy : IFederatedIdentityLinkingPolicy
{
    /// <summary>
    /// Gets the one principal that owns every matched identity.
    /// </summary>
    /// <param name="matches">The identities that assert the join key.</param>
    /// <returns>The identifier of the principal, or <see langword="null"/> when no identity matched or the matches
    /// belong to several principals, none of which the key singles out.</returns>
    private static string? GetSinglePrincipalIdOrDefault(
        IReadOnlyList<PersistedFederatedIdentity> matches
    )
    {
        string? principalId = null;
        foreach (var match in matches)
        {
            if (principalId is null)
            {
                principalId = match.PrincipalId;
            }
            else if (!string.Equals(principalId, match.PrincipalId, StringComparison.Ordinal))
            {
                return null;
            }
        }

        return principalId;
    }

    /// <inheritdoc />
    public async ValueTask<FederatedIdentityLinkDecision> ResolveLinkAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal user,
        IStoreManager storeManager,
        CancellationToken cancellationToken
    )
    {
        var settings = connection.Settings;

        var joinClaim = settings.GetValue(OpenIdSettingKeys.FederatedIdentityJoinClaim);
        var joinValue = user.FindFirstValue(joinClaim);
        if (string.IsNullOrEmpty(joinValue))
        {
            // No join key is asserted; nothing is recorded and nothing can be linked.
            return new FederatedIdentityLinkDecision();
        }

        // An unverified join key is neither recorded nor matchable, so it cannot become a takeover vector.
        if (settings.GetValue(OpenIdSettingKeys.FederatedIdentityRequireVerified))
        {
            var verifiedClaim = settings.GetValue(OpenIdSettingKeys.FederatedIdentityVerifiedClaim);
            if (!IsVerified(user, verifiedClaim))
            {
                return new FederatedIdentityLinkDecision();
            }
        }

        var joinKey = new FederatedIdentityJoinKey(joinClaim, joinValue);

        // Explicit-only linking records the verified join key for later explicit linking but never auto-attaches.
        if (settings.GetValue(OpenIdSettingKeys.FederatedIdentityExplicitOnly))
        {
            return new FederatedIdentityLinkDecision { JoinKey = joinKey };
        }

        var identityStore = storeManager.GetStore<IFederatedIdentityStore>();
        var matches = await identityStore.GetByJoinKeyAsync(joinKey, cancellationToken);

        return new FederatedIdentityLinkDecision
        {
            LinkedPrincipalId = GetSinglePrincipalIdOrDefault(matches),
            JoinKey = joinKey,
        };
    }

    private static bool IsVerified(ClaimsPrincipal user, string verifiedClaimName)
    {
        var value = user.FindFirstValue(verifiedClaimName);
        return bool.TryParse(value, out var verified) && verified;
    }
}
