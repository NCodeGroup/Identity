// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Tokens.ProofOfPossession;

/// <summary>
/// Provides the default implementation of the <see cref="IDPoPProofReplayCache"/> abstraction over the coordination
/// occurrence primitive, so DPoP proof replay (RFC 9449 §11.1) is detected by every node that shares the provider. The
/// occurrence tells exactly one of any number of concurrent presentations of a proof that it was recorded, and it fails
/// closed: when the provider cannot answer, it throws and the proof is refused.
/// </summary>
internal sealed class DefaultDPoPProofReplayCache(
    IOccurrenceService occurrences,
    TenantKeyspaces keyspaces,
    TimeProvider timeProvider
) : IDPoPProofReplayCache
{
    private const string Purpose = "dpop-jti";

    private IOccurrenceService Occurrences { get; } = occurrences;

    private TenantKeyspaces Keyspaces { get; } = keyspaces;

    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public async ValueTask<bool> TryRecordAsync(
        OpenIdContext openIdContext,
        string jwkThumbprint,
        string jti,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken
    )
    {
        // A proof already past its expiry is refused rather than recorded for no time at all.
        var now = TimeProvider.GetUtcNow();
        if (!CoordinationTimeToLives.TryCreateUntil(expiresWhen, now, out var timeToLive))
            return false;

        var keyspace = Keyspaces.ForTenant(openIdContext.Tenant.TenantId);
        var key = CoordinationKeys.Create(keyspace, Purpose, jwkThumbprint, jti);
        var status = await Occurrences.TryRecordAsync(key, timeToLive, null, cancellationToken);
        return status == OccurrenceStatus.Recorded;
    }
}
