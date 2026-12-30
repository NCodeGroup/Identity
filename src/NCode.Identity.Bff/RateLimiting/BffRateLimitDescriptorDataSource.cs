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
/// the host scope counts: on the <c>bff</c> surface, the per-minute limit of one remote address, at the
/// <see cref="RateLimitStages.Request"/> stage, and the per-minute limit of one signed-in user, at the
/// <see cref="RateLimitStages.Authenticated"/> stage, which <c>UseBff()</c> judges once it has resolved the request's
/// session; on the <c>bff-backchannel-logout</c> surface, the per-minute limit of the back-channel logout requests from
/// one remote address, at the <see cref="RateLimitStages.Request"/> stage, which counts apart from the address limit of
/// the <c>bff</c> surface. Each window slides over one minute.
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
    /// The order of each limit within its stage, which leaves room for a limit another package registers before it.
    /// </summary>
    private const int LimitOrder = 100;

    /// <summary>
    /// Gets the window of every limit of the surface: one minute, which slides.
    /// </summary>
    private static TimeSpan Window { get; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Selects the partition of the user limit: the digest of the issuer and the subject of the session whose
    /// <see cref="BffSessionMetadata"/> is the stage's subject, or <see langword="null"/> when the stage names no
    /// session, so the limit does not apply.
    /// </summary>
    /// <param name="context">The <see cref="RateLimitContext"/> of the request.</param>
    /// <returns>The digest of the session's issuer and subject, or <see langword="null"/>.</returns>
    internal static string? SelectUser(RateLimitContext context) =>
        context.Subject is BffSessionMetadata metadata
            ? CoordinationKeys.ComputeDigest(metadata.Issuer, metadata.Subject)
            : null;

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<RateLimitDescriptor> Collection
    {
        get
        {
            // bff_address: every request from one address, before UseBff() spends any check or store work on it. A
            // request without a remote address, such as one an in-process caller makes, is not limited by address.
            yield return new RateLimitDescriptor
            {
                Name = BffRateLimits.Address,
                Surfaces = [BffRateLimits.Surface],
                Stage = RateLimitStages.Request,
                Order = LimitOrder,
                Window = Window,
                IsSliding = true,
                DefaultLimit = DefaultAddressLimit,
                PartitionValueSelector = RateLimitSelectors.RemoteAddress,
            };

            // bff_user: every request of one signed-in user, whatever address it comes from, judged by UseBff() once a
            // guarded endpoint's request passed the checks and its session is resolved, before authorization.
            yield return new RateLimitDescriptor
            {
                Name = BffRateLimits.User,
                Surfaces = [BffRateLimits.Surface],
                Stage = RateLimitStages.Authenticated,
                Order = LimitOrder,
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
                Order = LimitOrder,
                Window = Window,
                IsSliding = true,
                DefaultLimit = DefaultBackChannelLogoutLimit,
                PartitionValueSelector = RateLimitSelectors.RemoteAddress,
            };
        }
    }
}
