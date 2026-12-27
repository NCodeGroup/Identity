// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.Bff.Frontends;
using NCode.Identity.Bff.Logging;

namespace NCode.Identity.Bff.Sessions;

/// <summary>
/// Ends every stored session whose frontend the set does not configure or configures as another client; one replica
/// works on a frontend at a time under an NCode.Coordination lease.
/// </summary>
/// <remarks>
/// <para>
/// The pass reads the store, not a remembered set of frontends, so a restart or an interrupted pass converges on the
/// next run. The pass decides from each record's own metadata and ends the session without any request to the
/// provider.
/// </para>
/// <para>
/// The pass names the clients that its frontends are configured as to the store, which skips them without reading their
/// sessions, so a pass over a set that matches the store reads only the client index.
/// </para>
/// </remarks>
// See ADR-1443.
internal class BffSessionRetirement(
    BffInstrumentedSessionStore store,
    IBffSessionManager sessions,
    ILeaseService leases,
    IOptions<CoordinationHostOptions> hostOptions,
    ILogger<BffSessionRetirement> logger
)
{
    /// <summary>
    /// Gets the host's keyspace under the segment <c>bff</c>, in which the lease of each frontend's retirement lies.
    /// </summary>
    private Keyspace Keyspace { get; } =
        new(hostOptions.Value.Cluster, [.. hostOptions.Value.KeyspaceSegments, "bff"]);

    /// <summary>
    /// Gets the key of the lease that guards the retirement of a frontend's sessions.
    /// </summary>
    /// <param name="frontend">The name of the frontend.</param>
    /// <returns>The key.</returns>
    private CoordinationKey LeaseKey(string frontend) =>
        Keyspace.CreateKey("retirement-lease", frontend);

    /// <summary>
    /// Ends the stored sessions of the frontends that the set removed or configured as another client, and forgets the
    /// key of a session whose record is already gone, so a later pass does not read it again.
    /// </summary>
    /// <param name="frontends">The set of frontends that the BFF serves.</param>
    /// <param name="cancellationToken">The token to cancel the pass.</param>
    /// <returns>
    /// <see langword="true"/> when every stale session was ended or already gone and no stale frontend was left to
    /// another holder of its lease; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="BffStoreUnavailableException">The session store could not be read or written.</exception>
    public virtual async ValueTask<bool> RetireAsync(
        BffFrontendSet frontends,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(frontends);

        var complete = true;
        BffSessionClient[] configuredClients = [.. frontends.Frontends.Select(x => x.Client)];
        var clients = await store.FindClientsAsync(configuredClients, cancellationToken);
        var groups = clients.GroupBy(x => x.Frontend, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var frontend = group.Key;
            var stale = new List<(BffSessionClient Client, string Reason)>();
            foreach (var client in group)
            {
                var reason = GetEndReason(client, frontends);
                if (reason is not null)
                    stale.Add((client, reason));
            }

            if (stale.Count == 0)
                continue;

            var leaseTimeToLive = new TimeToLive(frontends.Options.SessionRetirement.LeaseDuration);
            var leaseTerms = LeaseTerms.ForTimeToLive(leaseTimeToLive);
            var lease = await TryAcquireLeaseAsync(frontend, leaseTerms, cancellationToken);
            if (lease is null)
            {
                complete = false;
                continue;
            }

            try
            {
                foreach (var (client, reason) in stale)
                {
                    if (!await RetireClientAsync(client, reason, frontends, cancellationToken))
                        complete = false;
                }
            }
            finally
            {
                await ReleaseLeaseAsync(frontend, lease, CancellationToken.None);
            }
        }

        return complete;
    }

    /// <summary>
    /// Tries to take the lease on the retirement of a frontend's sessions.
    /// </summary>
    /// <param name="frontend">The name of the frontend.</param>
    /// <param name="terms">How long the lease lasts.</param>
    /// <param name="cancellationToken">The token to cancel the pass.</param>
    /// <returns>The grant, or <see langword="null"/> when another replica holds the lease.</returns>
    /// <exception cref="BffStoreUnavailableException">The lease could not be read or written.</exception>
    private async ValueTask<LeaseGrant?> TryAcquireLeaseAsync(
        string frontend,
        LeaseTerms terms,
        CancellationToken cancellationToken
    )
    {
        var key = LeaseKey(frontend);
        try
        {
            var result = await leases.TryAcquireAsync(key, terms, null, cancellationToken);
            return result.IsAcquired ? result.Grant : null;
        }
        catch (CoordinationException exception)
        {
            throw new BffStoreUnavailableException(
                "The BFF session retirement lease is unavailable.",
                exception
            );
        }
    }

    /// <summary>
    /// Releases a grant by its owner token, which leaves a lease that passed to another replica in place. A release
    /// that fails is logged and changes nothing: the lease expires on its own, so the result or the failure of the pass
    /// stands.
    /// </summary>
    /// <param name="frontend">The name of the frontend whose retirement the lease guards.</param>
    /// <param name="grant">The grant to release.</param>
    /// <param name="cancellationToken">The token to cancel the release.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private async ValueTask ReleaseLeaseAsync(
        string frontend,
        LeaseGrant grant,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await leases.ReleaseAsync(grant, null, cancellationToken);
        }
        catch (CoordinationException exception)
        {
            logger.RetirementLeaseReleaseFailed(exception, frontend);
        }
    }

    private async ValueTask<bool> RetireClientAsync(
        BffSessionClient client,
        string reason,
        BffFrontendSet frontends,
        CancellationToken cancellationToken
    )
    {
        var complete = true;
        var count = 0;
        var keys = await store.FindByClientAsync(client, cancellationToken);
        foreach (var key in keys)
        {
            try
            {
                if (await RetireSessionAsync(client, key, frontends, cancellationToken))
                    ++count;
            }
            catch (Exception exception)
                when (exception is not BffStoreUnavailableException
                    && !cancellationToken.IsCancellationRequested
                )
            {
                logger.FrontendSessionRetirementFailed(exception, client.Frontend, reason);
                complete = false;
            }
        }

        if (count > 0)
            logger.FrontendSessionsEnded(count, client.Frontend, reason);

        return complete;
    }

    /// <summary>
    /// Ends the session stored under the key when its record names a frontend the set removed or configures as another
    /// client, and forgets the key when the record is gone.
    /// </summary>
    /// <param name="client">The client whose index lists the key.</param>
    /// <param name="key">The store key of the session.</param>
    /// <param name="frontends">The set of frontends that the BFF serves.</param>
    /// <param name="cancellationToken">The token to cancel the pass.</param>
    /// <returns>
    /// <see langword="true"/> when this call ended the session; otherwise, <see langword="false"/>.
    /// </returns>
    private async ValueTask<bool> RetireSessionAsync(
        BffSessionClient client,
        string key,
        BffFrontendSet frontends,
        CancellationToken cancellationToken
    )
    {
        var record = await store.GetAsync(key, cancellationToken);
        if (record is null)
        {
            await store.ForgetEndedSessionAsync(client, key, cancellationToken);
            return false;
        }

        var metadata = record.Metadata;
        var recordReason = GetEndReason(metadata.Client, frontends);
        return recordReason is not null
            && await sessions.EndAsync(null, key, metadata, recordReason, cancellationToken);
    }

    private static string? GetEndReason(BffSessionClient client, BffFrontendSet frontends)
    {
        if (!frontends.TryGet(client.Frontend, out var found))
            return BffSessionEndReasons.FrontendRemoved;

        if (!found.IsConfiguredAs(client))
            return BffSessionEndReasons.ClientChanged;

        return null;
    }
}
