// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Clients;

/// <summary>
/// Provides the default implementation of the <see cref="IClientAssertionReplayCache"/> abstraction over the
/// coordination occurrence primitive, so client-assertion replay (RFC 7523 §3) is detected by every node that shares
/// the provider. The occurrence tells exactly one of any number of concurrent presentations of an assertion that it was
/// recorded, and it fails closed: when the provider cannot answer, it throws and the assertion is refused.
/// </summary>
internal sealed class DefaultClientAssertionReplayCache(
    IOccurrenceService occurrences,
    TenantKeyspaces keyspaces,
    TimeProvider timeProvider
) : IClientAssertionReplayCache
{
    private const string Purpose = "client-assertion-jti";

    private IOccurrenceService Occurrences { get; } = occurrences;

    private TenantKeyspaces Keyspaces { get; } = keyspaces;

    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public async ValueTask<bool> TryRecordAsync(
        OpenIdContext openIdContext,
        string clientId,
        string jti,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken
    )
    {
        // An assertion already past its expiry is refused rather than recorded for no time at all. An assertion without
        // an expiry is recorded for the longest time to live a provider keeps.
        var now = TimeProvider.GetUtcNow();
        if (!CoordinationTimeToLives.TryCreateUntil(expiresWhen, now, out var timeToLive))
            return false;

        var keyspace = Keyspaces.ForTenant(openIdContext.Tenant.TenantId);
        var key = CoordinationKeys.Create(keyspace, Purpose, clientId, jti);
        var status = await Occurrences.TryRecordAsync(key, timeToLive, null, cancellationToken);
        return status == OccurrenceStatus.Recorded;
    }
}
