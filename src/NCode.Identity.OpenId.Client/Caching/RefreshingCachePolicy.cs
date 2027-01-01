// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Client.Options;

namespace NCode.Identity.OpenId.Client.Caching;

/// <summary>
/// The timing rules of a <see cref="RefreshingCache{TValue}"/> lookup.
/// </summary>
/// <param name="RefreshInterval">How long a fetched value is fresh.</param>
/// <param name="MinimumRefreshInterval">The minimum time between two fetch attempts for the same key.</param>
/// <param name="StaleLifetime">How long a value may still be served when a refresh fails.</param>
/// <param name="FailureLifetime">
/// How long a failed first fetch of a key is remembered, so the same failure is thrown without another call. Zero means
/// a failure is not remembered.
/// </param>
internal readonly record struct RefreshingCachePolicy(
    TimeSpan RefreshInterval,
    TimeSpan MinimumRefreshInterval,
    TimeSpan StaleLifetime,
    TimeSpan FailureLifetime
)
{
    /// <summary>
    /// Creates the policy of a transport: the host's bounds come from <see cref="OpenIdClientOptions"/> and a failure
    /// is not remembered, the upstream bounds come from <see cref="OpenIdClientOptions.Upstream"/>.
    /// </summary>
    public static RefreshingCachePolicy Create(OpenIdClientOptions options, string transport)
    {
        if (string.Equals(transport, OpenIdClientTransports.Upstream, StringComparison.Ordinal))
        {
            var upstream = options.Upstream;
            return new RefreshingCachePolicy(
                upstream.RefreshInterval,
                upstream.MinimumRefreshInterval,
                upstream.StaleLifetime,
                upstream.FailureLifetime
            );
        }

        return new RefreshingCachePolicy(
            options.MetadataRefreshInterval,
            options.MinimumRefreshInterval,
            options.StaleLifetime,
            TimeSpan.Zero
        );
    }
}
