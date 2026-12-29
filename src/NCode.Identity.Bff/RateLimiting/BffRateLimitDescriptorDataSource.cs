// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using NCode.Identity.Coordination;
using NCode.Identity.RateLimiting;
using NCode.LiveCollections;

namespace NCode.Identity.Bff.RateLimiting;

/// <summary>
/// Provides an additive <see cref="RateLimitDescriptor"/> data source for the backend for frontend's rate limits, which
/// the host scope counts at the <see cref="RateLimitStages.Request"/> stage: on the <c>bff</c> surface, the per-minute
/// limit of one remote address, and the per-minute limit of one signed-in user, which applies once the request's
/// session is resolved; on the <c>bff-backchannel-logout</c> surface, the per-minute limit of the back-channel logout
/// requests from one remote address, which counts apart from the address limit of the <c>bff</c> surface. Each window
/// slides over one minute.
/// </summary>
internal sealed class BffRateLimitDescriptorDataSource : ICollectionDataSource<RateLimitDescriptor>
{
    /// <summary>
    /// The limit of <see cref="BffRateLimits.Address"/> when the host sets none: 1,200 requests a minute, 20 a second.
    /// </summary>
    public const int DefaultAddressLimit = 1200;

    /// <summary>
    /// The limit of <see cref="BffRateLimits.User"/> when the host sets none: 600 requests a minute, 10 a second.
    /// </summary>
    public const int DefaultUserLimit = 600;

    /// <summary>
    /// The limit of <see cref="BffRateLimits.BackChannelLogout"/> when the host sets none: 6,000 requests a minute, 100
    /// a second, which a provider that ends many sessions at once delivers from one address.
    /// </summary>
    public const int DefaultBackChannelLogoutLimit = 6000;

    /// <summary>
    /// The order of an address limit within the <see cref="RateLimitStages.Request"/> stage, which is judged before the
    /// user limit.
    /// </summary>
    private const int AddressOrder = 100;

    /// <summary>
    /// The order of the user limit within the <see cref="RateLimitStages.Request"/> stage, which is judged after the
    /// address limit.
    /// </summary>
    private const int UserOrder = 200;

    /// <summary>
    /// Gets the window of every limit of the surface: one minute, which slides.
    /// </summary>
    private static TimeSpan Window { get; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Selects the partition of the user limit: the digest of the issuer and the subject of the session that the
    /// request resolved, or <see langword="null"/> when the request has no session, so the limit does not apply.
    /// </summary>
    /// <param name="context">The <see cref="RateLimitContext"/> of the request.</param>
    /// <returns>The digest of the session's issuer and subject, or <see langword="null"/>.</returns>
    internal static string? SelectUser(RateLimitContext context)
    {
        var session = context.HttpContext.Features.Get<IBffSessionFeature>();
        if (session is null)
            return null;

        var metadata = session.Metadata;
        return CoordinationKeys.ComputeDigest(metadata.Issuer, metadata.Subject);
    }

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<RateLimitDescriptor> Collection
    {
        get
        {
            // bff_address: every request from one address. A request without a remote address, such as one an
            // in-process caller makes, is not limited by address.
            yield return new RateLimitDescriptor
            {
                Name = BffRateLimits.Address,
                Surfaces = [BffRateLimits.Surface],
                Stage = RateLimitStages.Request,
                Order = AddressOrder,
                Window = Window,
                IsSliding = true,
                DefaultLimit = DefaultAddressLimit,
                PartitionValueSelector = RateLimitSelectors.RemoteAddress,
            };

            // bff_user: every request of one signed-in user, whatever address it comes from, counted from the session
            // that the BFF's authentication resolved before the endpoint runs.
            yield return new RateLimitDescriptor
            {
                Name = BffRateLimits.User,
                Surfaces = [BffRateLimits.Surface],
                Stage = RateLimitStages.Request,
                Order = UserOrder,
                Window = Window,
                IsSliding = true,
                DefaultLimit = DefaultUserLimit,
                PartitionValueSelector = SelectUser,
            };

            // bff_backchannel_logout: every back-channel logout request from one address, counted apart from
            // bff_address, so the other requests from the provider's address never refuse a logout notification. A
            // request without a remote address is not limited by address.
            yield return new RateLimitDescriptor
            {
                Name = BffRateLimits.BackChannelLogout,
                Surfaces = [BffRateLimits.BackChannelLogoutSurface],
                Stage = RateLimitStages.Request,
                Order = AddressOrder,
                Window = Window,
                IsSliding = true,
                DefaultLimit = DefaultBackChannelLogoutLimit,
                PartitionValueSelector = RateLimitSelectors.RemoteAddress,
            };
        }
    }
}
