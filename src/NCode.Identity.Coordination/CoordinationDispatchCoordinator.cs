// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.Coordination.Logging;
using NCode.Identity.Dispatch;

namespace NCode.Identity.Coordination;

/// <summary>
/// Provides the <see cref="IDispatchCoordinator"/> over NCode.Coordination: a wake is a notification on the cell's
/// dispatch channel, a departure is a member that leaves the host membership group, a permit is one of a bound's N
/// one-slot semaphores, held under the host's session, and the claim owner names the host's session. Every key lies in
/// the host's keyspace, so the nodes of one cell share it.
/// </summary>
// See ADR-1558.
internal sealed class CoordinationDispatchCoordinator(
    INotificationService notifications,
    IMembershipService membership,
    ISemaphoreService semaphores,
    IHostSessionService sessions,
    IClaimService claims,
    IOptions<CoordinationHostOptions> hostOptions,
    TimeProvider timeProvider,
    Random random,
    ILogger<CoordinationDispatchCoordinator> logger
) : IDispatchCoordinator
{
    private const string WakePurpose = "dispatch-wake";
    private const string PermitPurpose = "dispatch-permit";

    /// <summary>
    /// Creates the claim owner of a session: the digest of its token, which bounds the owner's length and keeps the
    /// provider's token out of the database.
    /// </summary>
    /// <param name="session">The session of a node.</param>
    /// <returns>The owner its claims carry.</returns>
    internal static string CreateOwner(SessionId session) =>
        CoordinationKeys.ComputeDigest(session.Value);

    /// <summary>
    /// Creates the owner that names the claims of a node that holds no session: the digest of a random value.
    /// </summary>
    /// <returns>The owner of the claims of this process while it holds no session.</returns>
    private static string CreateSessionlessOwner()
    {
        var token = Guid.NewGuid().ToString("N");
        return CoordinationKeys.ComputeDigest("sessionless", token);
    }

    /// <summary>
    /// Gets the notification primitive that carries the wake.
    /// </summary>
    private INotificationService Notifications { get; } = notifications;

    /// <summary>
    /// Gets the membership primitive whose view tells which nodes left.
    /// </summary>
    private IMembershipService Membership { get; } = membership;

    /// <summary>
    /// Gets the semaphore primitive whose slots are the permits.
    /// </summary>
    private ISemaphoreService Semaphores { get; } = semaphores;

    /// <summary>
    /// Gets the host's coordination session.
    /// </summary>
    private IHostSessionService Sessions { get; } = sessions;

    /// <summary>
    /// Gets the claim primitive that gives a periodic pass to one node per interval.
    /// </summary>
    private IClaimService Claims { get; } = claims;

    /// <summary>
    /// Gets the options that name the host's keyspace and membership group.
    /// </summary>
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;

    /// <summary>
    /// Gets the clock that bounds the release of a permit.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the source of the slot a permit request starts at.
    /// </summary>
    private Random Random { get; } = random;

    /// <summary>
    /// Gets the logger.
    /// </summary>
    private ILogger<CoordinationDispatchCoordinator> Logger { get; } = logger;

    /// <summary>
    /// Gets the owner that names the claims of a node that holds no session, which no departure releases, so they
    /// expire on their own.
    /// </summary>
    private string SessionlessOwner { get; } = CreateSessionlessOwner();

    /// <summary>
    /// Gets the slots that deliveries of this node hold, so two of them never take the one slot a session may hold.
    /// </summary>
    private ConcurrentDictionary<CoordinationKey, byte> Held { get; } = new();

    /// <summary>
    /// Gets the keyspace the host's session and group live in.
    /// </summary>
    private Keyspace Keyspace
    {
        get
        {
            var options = HostOptions.Value;
            return new Keyspace(options.Cluster, [.. options.KeyspaceSegments]);
        }
    }

    /// <inheritdoc />
    public ValueTask<string> GetClaimOwnerAsync(CancellationToken cancellationToken)
    {
        var session = Sessions.Current;
        var owner = session is null ? SessionlessOwner : CreateOwner(session.Id);
        return ValueTask.FromResult(owner);
    }

    /// <inheritdoc />
    public async ValueTask PublishWakeAsync(CancellationToken cancellationToken)
    {
        try
        {
            var key = Keyspace.CreateKey(WakePurpose);
            var payload = "wake"u8.ToArray();
            await Notifications.PublishAsync(key, payload, null, cancellationToken);
        }
        catch (Exception exception)
        {
            // A wake is a hint, so every failure is absorbed, a timeout of the bounded token included.
            Logger.DispatchWakeNotPublished(exception);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<DispatchWake> WatchWakesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        var key = Keyspace.CreateKey(WakePurpose);
        var notifications = Notifications.SubscribeAsync(key, null, cancellationToken);

        // A resync, which tells this node it may have missed a wake, wakes it too.
        await foreach (var notification in notifications.WithCancellation(cancellationToken))
        {
            yield return default;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<string> WatchDeparturesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        var options = HostOptions.Value;
        var group = Keyspace.CreateKey(options.Group);
        var views = Membership.WatchAsync(group, null, cancellationToken);

        HashSet<string>? previous = null;
        await foreach (var view in views.WithCancellation(cancellationToken))
        {
            HashSet<string> current =
            [
                .. view.Members.Select(member => CreateOwner(member.Session)),
            ];
            if (previous is not null)
            {
                foreach (var owner in previous.Where(owner => !current.Contains(owner)))
                {
                    yield return owner;
                }
            }

            previous = current;
        }
    }

    /// <inheritdoc />
    public async ValueTask<IAsyncDisposable?> TryAcquirePermitAsync(
        DispatchPermitRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(request);

        var session =
            Sessions.Current
            ?? throw new InvalidOperationException("The host holds no coordination session.");
        var terms = LeaseTerms.ForSession(session.Id);

        // A session holds one slot of a semaphore, so a limit of N is N semaphores of one slot, and each delivery of
        // this node holds a different one.
        var first = Random.Next(request.Limit);
        for (var offset = 0; offset < request.Limit; offset++)
        {
            var slot = (first + offset) % request.Limit;
            var permit = await TryAcquireSlotAsync(request, slot, terms, cancellationToken);
            if (permit is not null)
            {
                return permit;
            }
        }

        return null;
    }

    /// <summary>
    /// Tries to take one slot of a bound, unless a delivery of this node holds it already.
    /// </summary>
    /// <param name="request">The bound the slot belongs to.</param>
    /// <param name="slot">The index of the slot.</param>
    /// <param name="terms">The terms that bind the slot to the host's session.</param>
    /// <param name="cancellationToken">The token that cancels the operation.</param>
    /// <returns>The permit, or <see langword="null"/> when another delivery holds the slot.</returns>
    /// <exception cref="InvalidOperationException">The semaphore cannot grant a slot.</exception>
    private async ValueTask<DispatchPermit?> TryAcquireSlotAsync(
        DispatchPermitRequest request,
        int slot,
        LeaseTerms terms,
        CancellationToken cancellationToken
    )
    {
        var slotName = slot.ToString(CultureInfo.InvariantCulture);
        var kind = request.Kind ?? string.Empty;
        var key = CoordinationKeys.Create(
            Keyspace,
            PermitPurpose,
            request.Scope,
            kind,
            request.Key,
            slotName
        );
        if (!Held.TryAdd(key, 0))
        {
            return null;
        }

        try
        {
            var result = await Semaphores.TryAcquireAsync(key, 1, terms, null, cancellationToken);
            if (result.Status == SemaphoreAcquireStatus.Full)
            {
                Held.TryRemove(key, out _);
                return null;
            }

            if (result.Grant is not { } grant || !result.IsAcquired)
            {
                throw new InvalidOperationException(
                    $"The semaphore of the dispatch permit was not acquired: {result.Status}."
                );
            }

            return new DispatchPermit(Semaphores, grant, Held, TimeProvider);
        }
        catch
        {
            Held.TryRemove(key, out _);
            throw;
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> TryClaimPassAsync(
        string pass,
        TimeSpan interval,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(pass);

        return PeriodicPassClaims.TryClaimAsync(
            Claims,
            HostOptions.Value,
            pass,
            interval,
            now,
            cancellationToken
        );
    }
}
