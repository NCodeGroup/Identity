// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using NCode.Identity.RateLimiting;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.GlobalDirectory.Server.RateLimiting;

/// <summary>
/// Provides an additive <see cref="RateLimitDescriptor"/> data source for the directory API's rate limits on the
/// <c>directory</c> surface, which the host scope counts: the per-minute limit of one remote address, judged before the
/// caller is authenticated, the token route's requests included, and the per-minute limit of one authenticated client,
/// a cell, judged once its bearer access token is validated. Each window slides over one minute, and each default
/// leaves room for the cells that share one egress address and for a cell's own polling and publishing.
/// </summary>
// See ADR-1246.
internal sealed class DirectoryRateLimitDescriptorDataSource
    : ICollectionDataSource<RateLimitDescriptor>
{
    /// <summary>
    /// The limit of <see cref="DirectoryRateLimits.Address"/> when the host sets none: 6,000 requests a minute, 100 a
    /// second, which the cells behind one egress address or one ingress controller share.
    /// </summary>
    public const int DefaultAddressLimit = 6000;

    /// <summary>
    /// The limit of <see cref="DirectoryRateLimits.Client"/> when the host sets none: 3,000 requests a minute, 50 a
    /// second, far above a cell's change-feed polling and outbox publishing.
    /// </summary>
    public const int DefaultClientLimit = 3000;

    /// <summary>
    /// The order of each limit within its stage, where it is the surface's only limit.
    /// </summary>
    private const int Order = 100;

    /// <summary>
    /// Gets the window of every limit of the surface: one minute, which slides.
    /// </summary>
    private static TimeSpan Window { get; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Selects the partition of the client limit: the <c>client_id</c> of the client the stage authenticated, or
    /// <see langword="null"/> when the stage names no caller or the caller has no client identifier, so the limit does
    /// not apply.
    /// </summary>
    /// <param name="context">The <see cref="RateLimitContext"/> of the request.</param>
    /// <returns>The caller's client identifier, or <see langword="null"/>.</returns>
    internal static string? SelectClient(RateLimitContext context) =>
        context.Subject is ClaimsPrincipal caller
        && caller.FindFirstValue(DirectoryAuthenticationGate.ClientIdClaimType)
            is { Length: > 0 } clientId
            ? clientId
            : null;

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<RateLimitDescriptor> Collection
    {
        get
        {
            // directory_address: every request from one address, before the token route reads its client assertion and
            // before the authentication gate validates a bearer token. A request without a remote address, such as one
            // an in-process caller makes, is not limited by address.
            yield return new RateLimitDescriptor
            {
                Name = DirectoryRateLimits.Address,
                Surfaces = [DirectoryRateLimits.Surface],
                Stage = RateLimitStages.Request,
                Order = Order,
                Window = Window,
                IsSliding = true,
                DefaultLimit = DefaultAddressLimit,
                PartitionValueSelector = RateLimitSelectors.RemoteAddress,
            };

            // directory_client: every request of one authenticated client, whatever address it comes from, judged by
            // the authentication gate once the client's bearer access token is validated.
            yield return new RateLimitDescriptor
            {
                Name = DirectoryRateLimits.Client,
                Surfaces = [DirectoryRateLimits.Surface],
                Stage = RateLimitStages.Authenticated,
                Order = Order,
                Window = Window,
                IsSliding = true,
                DefaultLimit = DefaultClientLimit,
                PartitionValueSelector = SelectClient,
            };
        }
    }
}
