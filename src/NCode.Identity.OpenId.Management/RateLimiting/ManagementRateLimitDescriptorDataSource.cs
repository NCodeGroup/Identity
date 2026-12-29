// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using NCode.Identity.RateLimiting;
using NCode.Jose;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Management.RateLimiting;

/// <summary>
/// Provides an additive <see cref="RateLimitDescriptor"/> data source for the management API's rate limits on the
/// <c>api</c> surface, which the host scope counts: the per-minute limit of one remote address, judged before the
/// caller is authenticated, and the per-minute limit of one authenticated management caller, judged once its access
/// token is validated. Each window slides over one minute.
/// </summary>
// See ADR-1246.
internal sealed class ManagementRateLimitDescriptorDataSource
    : ICollectionDataSource<RateLimitDescriptor>
{
    /// <summary>
    /// Selects the partition of the principal limit: the subject of the management caller the stage authenticated, or
    /// <see langword="null"/> when the stage names no caller or the caller has no subject, so the limit does not apply.
    /// </summary>
    /// <param name="context">The <see cref="RateLimitContext"/> of the request.</param>
    /// <returns>The caller's subject, or <see langword="null"/>.</returns>
    internal static string? SelectPrincipal(RateLimitContext context) =>
        context.Subject is ClaimsPrincipal caller
        && caller.FindFirstValue(JoseClaimNames.Payload.Sub) is { Length: > 0 } subject
            ? subject
            : null;

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<RateLimitDescriptor> Collection
    {
        get
        {
            // api_address: every request from one address, before the caller gate spends any authentication or store
            // work on it. A request without a remote address is not limited by address.
            yield return new RateLimitDescriptor
            {
                Name = ManagementRateLimits.Address,
                Surfaces = [ManagementRateLimits.Surface],
                Stage = RateLimitStages.Request,
                Order = 100,
                Window = TimeSpan.FromMinutes(1),
                IsSliding = true,
                DefaultLimit = ManagementRateLimits.DefaultAddressLimit,
                PartitionValueSelector = RateLimitSelectors.RemoteAddress,
            };

            // api_principal: every request of one authenticated caller, whatever address it comes from, judged by the
            // caller gate once the caller's access token is validated.
            yield return new RateLimitDescriptor
            {
                Name = ManagementRateLimits.Principal,
                Surfaces = [ManagementRateLimits.Surface],
                Stage = RateLimitStages.Authenticated,
                Order = 100,
                Window = TimeSpan.FromMinutes(1),
                IsSliding = true,
                DefaultLimit = ManagementRateLimits.DefaultPrincipalLimit,
                PartitionValueSelector = SelectPrincipal,
            };
        }
    }
}
