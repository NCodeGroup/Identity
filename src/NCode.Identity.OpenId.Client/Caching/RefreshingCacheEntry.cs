// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Client.Caching;

/// <summary>
/// The cached state of one key. Its properties are written only while holding <see cref="Gate"/>.
/// </summary>
internal sealed class RefreshingCacheEntry<TValue>
    where TValue : class
{
    /// <summary>
    /// Gets the gate that serializes the fetch of the key, so concurrent callers share one fetch.
    /// </summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>
    /// Gets or sets the last value fetched, or <see langword="null"/> when none has been fetched.
    /// </summary>
    public TValue? Value { get; set; }

    /// <summary>
    /// Gets or sets when <see cref="Value"/> was fetched, read from the cache's <see cref="TimeProvider"/> clock.
    /// </summary>
    public DateTimeOffset FetchedAt { get; set; }

    /// <summary>
    /// Gets or sets when the last fetch began, whether it succeeded or failed, read from the cache's
    /// <see cref="TimeProvider"/> clock.
    /// </summary>
    public DateTimeOffset LastAttemptAt { get; set; }

    /// <summary>
    /// Gets or sets the error of the last fetch, or <see langword="null"/> when that fetch succeeded.
    /// </summary>
    public OpenIdProviderException? Failure { get; set; }

    /// <summary>
    /// Gets or sets when <see cref="Failure"/> was recorded, read from the cache's <see cref="TimeProvider"/> clock.
    /// </summary>
    public DateTimeOffset FailedAt { get; set; }
}
