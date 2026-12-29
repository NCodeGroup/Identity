// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints;
using NCode.Identity.RateLimiting;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Provides an additive <see cref="RateLimitDescriptor"/> data source for the OpenID Provider's own rate limits and
/// daily quotas on the <c>openid</c> surface: the per-minute limits for a remote address, a tenant and an authenticated
/// client, the daily request quota, and the daily token-request quota. The per-minute address and tenant limits also
/// count the <c>interactive-authentication</c> surface, in the same counters, so a tenant's limits cap its protocol and
/// its interactive requests as one. The tenant limits that <see cref="DefaultTenantRateLimitDataSource"/> registers
/// give each its limit, overage and usage meters.
/// </summary>
// See ADR-1246.
internal class DefaultRateLimitDescriptorDataSource : ICollectionDataSource<RateLimitDescriptor>
{
    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<RateLimitDescriptor> Collection
    {
        get
        {
            // address, order 100: the narrowest per-minute limit is judged first, and a request it refuses is not
            // counted against the tenant, so one address over its own limit cannot spend the allowance every other
            // caller of the tenant shares. A request without a remote address is not limited by address. The
            // interactive surface's requests count in the same counter.
            yield return new RateLimitDescriptor
            {
                Name = RateLimitPartitions.Address,
                Surfaces =
                [
                    OpenIdRateLimitSurfaces.OpenId,
                    OpenIdRateLimitSurfaces.InteractiveAuthentication,
                ],
                Stage = RateLimitStages.Request,
                Order = 100,
                Window = TimeSpan.FromMinutes(1),
                IsSliding = true,
                PartitionValueSelector = RateLimitSelectors.RemoteAddress,
            };

            // tenant, order 200: the per-minute limit across every caller, judged after the address limit and before
            // the daily quota, so a request that only the tenant limit refuses does not spend the quota. The
            // interactive surface's requests count in the same counter.
            yield return new RateLimitDescriptor
            {
                Name = RateLimitPartitions.Tenant,
                Surfaces =
                [
                    OpenIdRateLimitSurfaces.OpenId,
                    OpenIdRateLimitSurfaces.InteractiveAuthentication,
                ],
                Stage = RateLimitStages.Request,
                Order = 200,
                Window = TimeSpan.FromMinutes(1),
                IsSliding = true,
                PartitionValueSelector = static _ => string.Empty,
            };

            // daily_requests, order 300: the daily quota is judged last, so a request a per-minute limit refuses does
            // not spend it. Only a metered request spends it; public metadata such as discovery and the key set never
            // does. A tier that sets an overage admits that many more requests past the quota as billable overage.
            yield return new RateLimitDescriptor
            {
                Name = RateLimitPartitions.DailyRequests,
                Surfaces = [OpenIdRateLimitSurfaces.OpenId],
                Stage = RateLimitStages.Request,
                Order = 300,
                Window = TimeSpan.FromDays(1),
                PartitionValueSelector = SelectMeteredRequest,
            };

            // client, order 100: the only limit of the client-authentication stage, which a confidential client reaches
            // once it has authenticated. A public client is not an authenticated subject, so the selector returns null
            // for it and the limit does not apply.
            yield return new RateLimitDescriptor
            {
                Name = RateLimitPartitions.Client,
                Surfaces = [OpenIdRateLimitSurfaces.OpenId],
                Stage = OpenIdRateLimitStages.ClientAuthentication,
                Order = 100,
                Window = TimeSpan.FromMinutes(1),
                IsSliding = true,
                PartitionValueSelector = SelectClient,
            };

            // daily_token_requests, order 100: the only limit of the token-request stage, so a token request that the
            // client limit refused has not spent the token-request quota.
            yield return new RateLimitDescriptor
            {
                Name = RateLimitPartitions.DailyTokenRequests,
                Surfaces = [OpenIdRateLimitSurfaces.OpenId],
                Stage = OpenIdRateLimitStages.TokenRequest,
                Order = 100,
                Window = TimeSpan.FromDays(1),
                PartitionValueSelector = static _ => string.Empty,
            };
        }
    }

    /// <summary>
    /// Selects the partition of the <c>daily_requests</c> quota: every metered request counts in one partition, and a
    /// request whose endpoint is not metered, such as public metadata, is not counted.
    /// </summary>
    /// <param name="context">The <see cref="RateLimitContext"/> of the request.</param>
    /// <returns>The empty partition value, or <see langword="null"/> when the request's endpoint is marked not metered,
    /// so the quota does not apply to it.</returns>
    private static string? SelectMeteredRequest(RateLimitContext context) =>
        context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IOpenIdEndpointMeteredMetadata>()
            is { IsMetered: false }
            ? null
            : string.Empty;

    /// <summary>
    /// Selects the partition of the <c>client</c> limit: the identifier of the confidential client the stage
    /// authenticated.
    /// </summary>
    /// <param name="context">The <see cref="RateLimitContext"/> of the request.</param>
    /// <returns>The client's identifier, or <see langword="null"/> when the context's subject is not an
    /// <see cref="OpenIdClient"/>, so the limit does not apply to the request.</returns>
    private static string? SelectClient(RateLimitContext context) =>
        context.Subject is OpenIdClient client ? client.ClientId : null;
}
