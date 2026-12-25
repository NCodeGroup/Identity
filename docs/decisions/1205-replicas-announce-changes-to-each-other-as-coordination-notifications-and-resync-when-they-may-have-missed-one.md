# 1205. Replicas announce changes to each other as coordination notifications and resync when they may have missed one

- **Status:** Accepted
- **Date:** 2026-12-25
- **Deciders:** NCode Group
- **Refines:** [project-template ADR-0140](project-template/0140-replicas-converge-through-reconciliation.md)

## Context

A tenant is materialized once and then served from `IOpenIdTenantCache`. Every management write to a tenant (its record,
its settings, a secret or its deletion) sends a `TenantChangedCommand` after it commits, and the default handler evicts
the tenant from the cache of the replica that handled the write, and seeds it when its settings changed
([ADR-1169](1169-every-tenant-is-provisioned-with-a-persisted-key-for-each-configured-algorithm-it-uses.md)).

Any replica may serve the next request
([ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md)), and an eviction on one
replica does not reach the others. A replica that keeps a cached tenant would:

- keep serving a tenant after it was disabled, deleted or given a new issuer;
- advertise an algorithm that the tenant's settings began to permit before it published the key, because the replica
  that seeded the key and the replica that served the request are not the same.

A materialized tenant holds live providers and keys and cannot be shared, so a replica that changes shared state tells
the others, and each drops what it cached. A change notice is a best-effort hint carrying an identifier, as
project-template ADR-0140 decides.

The hosts compose NCode.Coordination and declare the change-notification need, `identity.change-notification`, as
at-most-once delivery with gap detection
([ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)).
Its notification service numbers each message on a topic and tells a subscriber to resync when it may have missed one,
so a replica learns of a gap instead of guessing at one.

## Decision

1. **A replica announces a change through a seam of its own.** `NCode.Identity.OpenId.Core` defines, in the namespace
   `NCode.Identity.OpenId.Coordination`:
   - the internal `IChangeNotifier.PublishAsync(topic, message, cancellationToken)`, which announces a string message on
     a named topic;
   - the public `IChangeNotificationHandler`, with a `Topic`, `HandleAsync(message, cancellationToken)` and
     `HandleResyncAsync(cancellationToken)`. A handler is registered with `TryAddEnumerable`, and several handlers may
     share a topic.

   Topics are an open vocabulary compared ordinally ([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)).
2. **A topic is a coordination notification topic.** `ChangeNotifier` publishes the UTF-8 message through
   `INotificationService.PublishAsync` on the key `change-notification/<topic>` in the host's keyspace, which
   `CoordinationHostOptions` names, so the hosts of one cluster share a topic and another cluster never sees it. The
   provider `Coordination:Provider` names carries it, under the `identity.change-notification` requirement, so a
   deployment of several replicas needs no second store for its announcements. A publish failure throws to the
   publisher, which decides what the loss means.
3. **One hosted service subscribes this replica.** `ChangeNotificationSubscriber` subscribes to the topic of every
   registered handler and hands each message, in order, to that topic's handlers on whichever replica receives it, the
   publisher's included, so a feature handles its own change and another replica's in one place. A handler is
   idempotent; its failure is logged (`ChangeNotificationHandlerFailed`), the remaining handlers still run, and the
   failure never reaches the publisher or ends the subscription.
4. **A resync replaces a guess.** The notification service yields a resync first on every subscription, because a
   message published before it took effect did not reach the replica, and again whenever it detects a gap. The
   subscriber calls `HandleResyncAsync` on each handler of the topic for every resync. A subscription that fails is
   logged (`ChangeNotificationSubscriptionFailed`) and opened again after 5 seconds, beginning with a resync.
5. **A message carries an identifier, never data.** The topics in use are `tenant-changed` (the tenant identifier),
   `team-changed` (the team identifier), `platform-settings-changed` and `master-key-changed`
   ([ADR-1407](1407-a-master-key-rotates-its-data-keys-are-rewrapped-and-it-is-destroyed-once-unnamed.md)).
6. **A tenant change is announced on `tenant-changed`.**
   - `TenantChangedHandler` evicts the tenant from this replica's cache, seeds it when its settings changed, and
     announces in a `finally` block, so the announcement follows a seed that failed: the change is committed either way.
   - `TenantChangeNotificationHandler` evicts the tenant on whichever replica receives the announcement. The eviction is
     idempotent, so the second eviction on the publishing replica is harmless.
   - A publish failure is logged (`TenantChangeNotificationFailed`) and swallowed, because the write has committed.
7. **A missed message is bounded.** The announcement shortens the window; it is not the mechanism that closes it. On a
   resync the tenant and team handlers revalidate their cached entries by row token and evict only those whose row
   changed, evicting everything when revalidation fails
   ([ADR-1416](1416-a-replica-that-may-have-missed-announcements-evicts-only-teams-and-tenants-whose-row-changed.md)).
   The platform handler re-reads the platform settings, and the master-key handler evicts every cached key. A cached
   tenant lives at most its cache lifetime
   ([ADR-1412](1412-a-settings-change-reaches-every-replica-at-once-and-is-reconciled-per-team-against-what-changed.md)),
   so a replica that missed an announcement for any other reason, such as a publisher that could not reach the provider,
   serves the tenant for a bounded time.
8. **A new cross-replica invalidation is a topic and an `IChangeNotificationHandler`,** never a change to the seam or
   the subscriber.

## Options considered

- **The shared-state broadcast port.** Rejected: its Valkey adapter cannot tell a replica that it missed a message, so a
  replica revalidates on every reconnection, and a deployment needs Valkey beside its coordination provider for its
  announcements.
- **NCode.Coordination's cache-invalidation service.** Rejected: it ships in the implementation package, which only the
  hosts reference, and its keyed invalidations would still need a topic per feature to carry an identifier.
- **Redis Streams with consumer groups.** Rejected: delivery is at least once, but each replica needs its own consumer
  group and the streams need trimming. An eviction is idempotent and a resync revalidates, so a lost message costs a
  bounded delay that at-least-once delivery does not repay.
- **Polling a tenant version column.** Rejected: it costs every replica a query for every cached tenant, and it still
  leaves a window of one poll interval.
- **Chosen:** coordination notifications behind a seam of Core's, carrying identifiers as hints and resyncing on a gap.

## Consequences

- A deployment of several replicas announces its changes through the coordination provider it already configures. With
  the in-process provider a change reaches the replica's own handlers, and that provider declares a single node.
- A change reaches every replica at once instead of after the polls and the entry's expiration, and a replica that may
  have missed one revalidates when the provider says so.
- A provider outage fails no management write: the publisher logs the failure and the replicas converge as decision 7
  describes.
- The shared-state `IReplicaBroadcaster` port carries no feature's announcements.

## References

- [project-template ADR-0140](project-template/0140-replicas-converge-through-reconciliation.md) — replicas converge
  through reconciliation
- [ADR-1416](1416-a-replica-that-may-have-missed-announcements-evicts-only-teams-and-tenants-whose-row-changed.md) —
  reconciliation of missed announcements
- [ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)
  — the coordination provider and the change-notification need
- `src/NCode.Identity.OpenId.Core/Coordination/`
