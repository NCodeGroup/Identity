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
/// one-minute window, so a setup token cannot be guessed by brute force. The attempts without a remote address count
/// together in one partition, so no request escapes the limit.
/// </summary>
// See ADR-1246 and ADR-1512.
internal sealed class SetupRateLimitDescriptorDataSource
    : ICollectionDataSource<RateLimitDescriptor>
{
    /// <summary>
    /// The partition of the setup attempts that have no remote address, which no remote address's partition can equal.
    /// </summary>
    internal const string UnknownAddressPartition = "unknown";

    /// <summary>
    /// Selects the partition of a setup attempt: its remote address, an IPv6 address by its <c>/64</c>, as
    /// <see cref="RateLimitSelectors.RemoteAddress"/> counts it, or <see cref="UnknownAddressPartition"/> when the
    /// request has no remote address.
    /// </summary>
    /// <param name="context">The <see cref="RateLimitContext"/> of the request.</param>
    /// <returns>The partition of the attempt.</returns>
    internal static string SelectAttempt(RateLimitContext context) =>
        RateLimitSelectors.RemoteAddress(context) ?? UnknownAddressPartition;

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<RateLimitDescriptor> Collection
    {
        get
        {
            // setup_attempts: every attempt from one address, an IPv6 address by its /64, in a fixed minute, and every
            // attempt without a remote address in one partition. The surface gives a scope only to the attempts it
            // serves, so the pages, their assets and the status are not counted.
            yield return new RateLimitDescriptor
            {
                Name = SetupRateLimits.Attempts,
                Surfaces = [SetupRateLimits.Surface],
                Stage = RateLimitStages.Request,
                Order = 100,
                Window = TimeSpan.FromMinutes(1),
                IsSliding = false,
                DefaultLimit = SetupDefaults.SetupAttemptsPerMinute,
                PartitionValueSelector = SelectAttempt,
            };
        }
    }
}
