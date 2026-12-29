// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using NCode.Identity.RateLimiting;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Setup.RateLimiting;

/// <summary>
/// Provides an additive <see cref="RateLimitDescriptor"/> data source for the setup surface's one rate limit, which the
/// host scope counts: the setup attempts of one remote address, token checks and root creations together, in a fixed
/// one-minute window, so a setup token cannot be guessed by brute force.
/// </summary>
// See ADR-1246 and ADR-1512.
internal sealed class SetupRateLimitDescriptorDataSource
    : ICollectionDataSource<RateLimitDescriptor>
{
    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<RateLimitDescriptor> Collection
    {
        get
        {
            // setup_attempts: every attempt from one address, an IPv6 address by its /64, in a fixed minute. The
            // surface gives a scope only to the attempts it serves, so the pages, their assets and the status are not
            // counted. A request without a remote address is not limited by address.
            yield return new RateLimitDescriptor
            {
                Name = SetupRateLimits.Attempts,
                Surfaces = [SetupRateLimits.Surface],
                Stage = RateLimitStages.Request,
                Order = 100,
                Window = TimeSpan.FromMinutes(1),
                IsSliding = false,
                DefaultLimit = SetupDefaults.SetupAttemptsPerMinute,
                PartitionValueSelector = RateLimitSelectors.RemoteAddress,
            };
        }
    }
}
