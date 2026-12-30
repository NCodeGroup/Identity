# 1558. A dispatched job commits with its change to a database outbox that the cell's replicas drain under claims

- **Status:** Accepted
- **Date:** 2026-12-29
- **Deciders:** NCode Group
- **Refines:** [project-template ADR-0141](project-template/0141-side-effects-after-a-commit-go-through-an-outbox.md), [project-template ADR-0142](project-template/0142-data-that-grows-with-use-is-pruned-in-bounded-batches.md)

## Context

Deferred work runs through one port, `IJobDispatcher`, that a deployment replaces by registering its own
([ADR-1242](1242-deferred-work-runs-through-a-replaceable-job-dispatch-port-with-a-concurrent-in-process-default.md)).
Its jobs are effects a person or a relying party depends on: the CIBA ping and push
([ADR-1085](1085-ciba-is-a-pending-request-in-the-grant-store-delivered-by-poll-ping-or-push.md)), the back-channel
logout notification
([ADR-1380](1380-logout-ends-the-session-found-in-server-state-confirmed-when-unsure-and-notifies-relying-parties.md)),
outbound mail
([ADR-1532](1532-outbound-mail-is-a-port-that-composes-each-queued-message-at-delivery-for-a-replaceable-transport-with-smtp-and-amazon-ses-adapters.md))
and the key maintenance of the secret-protection hierarchy
([ADR-1478](1478-a-background-job-destroys-the-key-management-service-keys-that-no-stored-secret-names.md)). A push-mode
CIBA client never polls, so a lost push is a lost sign-in.

The forces on a durable backend:

- **The commit and the job are one fact.** A job handed over after the commit is lost when the process stops between the
  two, and one handed over before it is a phantom when the transaction rolls back, whatever the backend. Only a job
  written in the transaction of its change survives both (project-template ADR-0141).
- **Replicas are disposable.** Every service runs at least two replicas, any of which is replaced at any time
  ([ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md), principles 1, 4 and
  5), so a job outlives the replica that dispatched it and is never run by two at once without cause.
- **A cell fails alone.** A cell is a host, its PostgreSQL database, its Valkey and its keys in one region, and no cell
  holds another cell's state (ADR-1134, principle 12;
  [ADR-1411](1411-a-platform-is-a-global-directory-over-independent-cells-and-a-cells-tenants-share-one-database.md)).
  The cell's database already holds every table the host writes, in one `OpenIdDbContext` that the Entity Framework
  slices share ([ADR-1052](1052-entity-framework-persistence-is-a-reusable-framework-that-domain-slices-plug-into.md),
  [ADR-1073](1073-one-postgresql-database-holds-the-hosts-schema-and-key-ring-migrated-by-a-worker-and-drift-checked.md)).
- **A job can carry a secret.** A push job carries issued tokens, a logout job a signed `logout_token` and a mail job
  its one-time code. Every stored secret is an envelope under its owner's master key
  ([ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md)),
  and a row never holds a secret in a form a database reader could use (project-template ADR-0146).
- **The nodes already coordinate.** Every host composes NCode.Coordination over the cell's provider and holds a
  coordination session for its lifetime
  ([ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)):
  notifications reach every replica
  ([ADR-1205](1205-replicas-announce-changes-to-each-other-as-coordination-notifications-and-resync-when-they-may-have-missed-one.md)),
  membership says which nodes are alive, semaphores bound work across nodes and claims give a periodic pass to one
  replica. NCode.Coordination holds small shared state and is no broker: its RESP provider keeps state only while its
  server runs, so it is no place for the only copy of a job.
- **Tenants share a cell.** One tenant's burst of jobs, or one receiver that never answers, must not hold every other
  tenant's deliveries, and a job runs under its own tenant's context
  ([ADR-1018](1018-tenant-selection-is-shared-and-tenant-bound-rows-are-scoped-at-the-persistence-layer.md),
  [ADR-1036](1036-one-factory-materializes-every-openid-context-for-a-request-an-addressed-tenant-or-a-job.md)).
- **The vocabulary is open.** A package adds a job kind by registering it, never by editing the dispatcher
  ([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)).

The decision is right when no committed change loses its job across a replica's crash, a rollout or a failover of the
coordination provider, when no rolled-back change sends one, when a database dump reveals no job's secret, and when an
operator sees the age of the oldest pending job and every parked one.

## Decision

**A job is written to a `DispatchJobs` table in the cell's database, in the unit of work of the change it follows, as a
registered kind with a protected payload; every replica of the cell drains the table under expiring claims taken with
`FOR UPDATE SKIP LOCKED` on the database's clock; and NCode.Coordination wakes the drainers, releases the claims of
departed nodes and bounds concurrent deliveries, without ever holding a job.** This outbox dispatcher is the server's
dispatcher, and PostgreSQL is its reference store.

### Enlistment

1. **A job enlists in its change's unit of work.** `IJobDispatcher.DispatchAsync(unitOfWork, job, options, …)` adds the
   job's row to the caller's `IStoreManager`, and the caller's `SaveChangesAsync` commits the change and the row
   together, or neither. A producer whose change is in the database dispatches inside that unit of work: the CIBA
   decision, the session end that notifies relying parties, and the master key rotation that schedules its rewrap. The
   function that decides a change may run again after a lost race, so it has no side effect of its own: a job whose
   creation is not repeatable, such as a CIBA push's tokens, is created once per call and reused by the attempts that
   follow, and a job whose creation can fail, such as a logout token, is built before the change's writes are staged and
   is skipped rather than failing the change.
2. **A job with no change of its own dispatches alone.** `IJobDispatcher.DispatchAsync(job, options, …)` commits a unit
   of work that holds only the row, for a periodic pass's job, such as the remote key sweep, and for an effect whose
   change lives outside the database, such as the mail that follows an email code kept in a coordination record.
3. **A commit wakes the drainers.** The slice's save interceptor sees the rows a save inserted and, after the commit,
   publishes a wake on the cell's dispatch channel, on a bounded token of its own
   ([ADR-1351](1351-work-that-follows-a-committed-change-runs-on-its-own-bounded-token.md)), as the directory outbox
   wakes its publisher. A lost wake delays a job by one poll interval and loses nothing.

### The row

4. **A job is a registered kind.** `AddDispatchJobHandler<TJob, THandler>(kind)` registers the job type under a stable
   kind name with its handlers, its serializer, its timeout and its concurrency descriptor. The row stores the kind,
   never a CLR type name, and the payload is the job serialized by the schema-versioned `IPersistedPayloadSerializer`
   ([ADR-1395](1395-grant-payloads-have-one-versioned-serializer-and-a-stored-record-missing-written-members-fails-closed.md)),
   so a job is plain data and a member it lacks fails closed.
5. **A payload is an envelope.** `IDispatchPayloadProtector` protects each payload under the master key of its owner,
   the job's tenant or the platform, with the purpose `dispatch-job-payload` and the row's id as the item id, so a
   payload copied to another row, tenant or purpose does not decrypt. The master key rewrap covers these envelopes as it
   covers grant payloads, and deleting a tenant deletes its rows. The row holds its id (a UUIDv7 from
   `ISurrogateKeyGenerator`,
   [ADR-1517](1517-internal-surrogate-keys-are-uuidv7-minted-in-process-behind-one-seam-and-never-reach-a-caller.md)),
   the kind, the tenant, the envelope, its state (`pending`, `delivered` or `parked`), its attempt count and retry
   hints, the time it is due, its claim and its creation and completion times. A failure is recorded as its exception
   type and event id, never its message, which can carry a receiver's answer.

### The drain

6. **Every replica drains the cell's table.** A hosted drainer claims a batch of due rows of the kinds its node's runner
   runs, as `IDispatchJobRunner.CanRun` answers, and the default runner runs each kind whose handler the node registers:
   one statement updates the rows that a `SELECT … FOR UPDATE SKIP LOCKED` picks in order of their due time, setting the
   claim's owner, the node's coordination session, a random claim token and an expiry, all on the database's clock. The
   statement holds no lock past itself, so a delivery that waits on a slow receiver holds only its claim. A row whose
   kind the node does not run stays for a node that does, so replicas of two releases drain side by side during a
   rollout, and a job the default runner finds no handler for fails its attempt rather than completing unrun.
7. **A claim expires.** A claim lasts `ClaimDuration`, which the options validator requires to exceed the longest
   registered job timeout, and a row whose claim expired is claimed again. A completion, a retry or a park updates the
   row only while it still holds the token the drainer claimed it with, so a drainer whose claim expired changes
   nothing. The drainer records each outcome in a unit of work of its own, on a token bounded as work that follows a
   committed change is ([ADR-1351](1351-work-that-follows-a-committed-change-runs-on-its-own-bounded-token.md)), so a
   host that stops as a job ends still records it; an outcome it cannot record is logged, and the job's claim expires.
8. **A job runs under its owner.** The drainer unprotects the payload and runs the kind's handlers in one async scope
   under the scope `IDispatchJobOwnerContext` begins, the tenant's ambient scope for a tenant's job, as the in-process
   drain runs them; a handler that needs the tenant's `OpenIdContext` materializes it through
   `IOpenIdContextFactory.CreateForBackgroundAsync`. A handler is idempotent on `DispatchContext.DispatchId`, because
   delivery is at least once.
9. **A failure backs off with jitter, then parks.** A failed attempt reschedules the row once, however many handlers
   failed, after the job's exponential back-off with full jitter. A row whose attempts are exhausted is parked: kept,
   logged at Error and counted. A payload that does not decrypt, or that the serializer refuses, parks the row at once,
   failing closed, while any other failure to read it, such as a key management service that cannot be reached, fails
   the attempt as a handler's failure does. A person lists the parked rows without their payloads, and retries or
   discards one, through the management API, authorized at the cell's node before it reads
   ([ADR-1424](1424-a-management-route-authorizes-at-the-node-it-names-before-it-reads-through-replaceable-validators.md)):
   retrying returns the row to pending, due at once, with its attempts reset, and tells the drainers, and discarding
   deletes the row and its payload. Each is one statement conditional on the row being parked, so a drainer never races
   it, and the route answers `404` from the statement's outcome. A row's identifier in the API is an opaque,
   authenticated handle that only the cell that listed it reads, never the row's surrogate key.
10. **A delivered row keeps no payload.** Completion erases the envelope with the state change, and a periodic pass,
    which one replica runs per interval through `PeriodicPassClaims`, deletes delivered rows older than
    `DeliveredRetention` in bounded batches.

### What NCode.Coordination does

11. **It wakes, releases and bounds, and the database decides.** Each use is a need in `IdentityCoordinationNeeds`, so a
    host whose provider cannot keep it fails to start:
    - a notification on the cell's dispatch channel wakes the drainers, which otherwise poll every `PollInterval`;
    - membership tells the drainers when a node leaves, and they release the claims its session held at once, instead of
      after their expiry;
    - session-bound semaphores bound the concurrent deliveries of one concurrency key across the cell, such as the
      origin of a receiver's endpoint, at the limit its kind declares, and one tenant's in-flight jobs at
      `MaxInFlightPerTenant`; a session holds one slot of a semaphore, so a limit of N is N semaphores of one slot and
      each delivery of a node holds a different one, which ends with the node's session; a job that finds no permit is
      released with a short jittered delay and spends no attempt;
    - a periodic-pass claim gives the prune pass to one replica per interval.

    An outage of the provider costs only speed and fairness: the drainers poll, a departed node's claims expire on
    their own, and a job whose kind declares a concurrency limit waits for a permit. No job is lost or run twice at once
    because the provider failed.

### Composition and topology

12. **The server composes the outbox dispatcher.** `NCode.Identity.Dispatch` holds the outbox dispatcher and its drainer
    beside the in-process adapter, `NCode.Identity.Dispatch.Abstractions` the store contract and the payload protector
    seam, and the slice `NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch` the `DispatchJobs` entity, its
    PostgreSQL claim statement and the save interceptor, in the shared `OpenIdDbContext`. `NCode.Identity.OpenId.Core`
    implements the protector over `ISecretProtectorProvider`. `AddIdentityServer()` registers the outbox dispatcher, and
    the in-process adapter stays for a composition without a store. The deployment posture refuses the in-process
    adapter
    ([ADR-1370](1370-a-host-runs-the-deployment-posture-unless-configured-for-local-development-and-always-names-its-root-key-provider.md)),
    because it loses its jobs with its process however many replicas run.
13. **The drain runs in the host's replicas.** Each replica of a cell's host drains its cell's table, so the queue needs
    no service of its own. `Dispatch:Drain:Enabled` turns a replica's drainer off, so a deployment can run the same
    image as a separate worker deployment of the cell and leave its serving replicas to serve. No drainer runs as a
    sidecar, and no queue spans cells.
14. **A broker or a scheduler is a relay behind the outbox.** The drainer hands each claimed row to a runner, whose
    default runs the kind's handlers in process. A package may register a runner that runs a kind by forwarding its rows
    to a broker or a scheduler, which then owns their delivery; the outbox stays the commit point, so a deployment that
    adopts one keeps the guarantee of item 1.

## Options considered

- **The in-process adapter alone.** Rejected: it loses every queued job with its process and sends a job whose change
  rolled back, which project-template ADR-0141 rules out for an effect that must happen.
- **Quartz.NET as the reference backend.** Rejected as the reference: its clustered ADO.NET job store shares the
  database and fires a stored job on one node, but a job scheduled outside the caller's transaction keeps the gap of
  item 1, it adds its own tables, migrations and cluster check-in to a workload of one-shot deliveries that needs no
  calendar or cron, and it carries the job's data in its own format, outside the envelopes of ADR-1235. A deployment
  that wants its dashboard adopts it as a relay behind the outbox (item 14).
- **A message broker, such as RabbitMQ or Amazon SQS.** Rejected as the reference: it is a further service in every
  cell, against the cell's fixed composition of ADR-1411, and it still needs an outbox to publish after the commit. It
  stays a relay a package can add.
- **NCode.Coordination as the queue.** Rejected: its providers hold small shared state and declare at most the
  durability of their server, volatile for RESP, so a provider's restart would lose the only copy of a job, and the job
  could not commit with a change in the database.
- **Partition ownership instead of row claims.** Rejected: assigning partitions of the table to nodes through
  `IPartitionOwnershipService` makes every job's progress wait on the provider and on rebalancing, while a claim taken
  with `SKIP LOCKED` needs only the database that holds the row, and the cell's volume of deliveries does not contend on
  it.
- **Minting a CIBA push's tokens at delivery.** Rejected: each retry would issue another set of tokens, and a delivery
  whose answer was lost would leave two sets valid. The tokens are minted once, at the decision, and their envelope is
  erased when they are delivered.
- **A database outbox drained under claims, coordinated through NCode.Coordination.** Chosen.

## Consequences

- A committed change keeps its job across a replica's crash, a rollout and a failover of the coordination provider, and
  a rolled-back change sends none. The port's enlistment and the deployment posture's refusal of the in-process adapter
  give the outbox that project-template ADR-0141 asks for, which the in-process default of ADR-1242 does not.
- Delivery is at least once and unordered: a handler is idempotent on its dispatch id, and a job that needs an order
  carries a sequence its handler checks.
- A job costs one row written in its change's transaction, one claim statement and one completion, and the cell's
  database grows by the pending and recently delivered rows until the prune pass deletes them.
- The operator alerts on the oldest pending row's age and the parked rows' count, which the drainer reports as metrics
  ([ADR-1197](1197-telemetry-has-one-owner-per-signal-bounded-attributes-and-spans-that-mirror-their-histograms.md)),
  and acts on a parked row through the management API.
- A tenant's job runs only while its master key and its row exist, so deleting a tenant ends its pending deliveries, and
  a tenant's move between cells
  ([ADR-1514](1514-a-tenant-moves-between-cells-of-one-region-through-an-encrypted-export-and-import.md)) settles its
  pending rows on the source cell before the tenant leaves it.
- Producers whose change is in the database pass their unit of work to the dispatcher, so the services that own those
  changes, such as `IPersistedGrantService`, take the jobs their change dispatches.
- The claim statement is PostgreSQL's. A store on another database implements `IDispatchJobStore` with its own claim
  that skips locked rows.
- Smell: a producer that dispatches after its own `SaveChangesAsync`, a job that names a CLR type in its row, a payload
  written unprotected, a drainer that holds a row lock across a delivery, or a job whose only copy is a coordination
  primitive.

## References

- Issue [#25](https://github.com/NCodeGroup/Identity/issues/25): the durable job dispatcher.
- [project-template ADR-0141](project-template/0141-side-effects-after-a-commit-go-through-an-outbox.md): a side effect
  that must follow a commit goes through an outbox;
  [project-template ADR-0142](project-template/0142-data-that-grows-with-use-is-pruned-in-bounded-batches.md): data that
  grows with use is pruned in bounded batches;
  [project-template ADR-0146](project-template/0146-secrets-are-never-logged-compared-in-constant-time-and-shown-once.md):
  secrets are never logged.
- [ADR-1242](1242-deferred-work-runs-through-a-replaceable-job-dispatch-port-with-a-concurrent-in-process-default.md):
  the job-dispatch port and its in-process adapter.
- [ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md):
  the hosts' composition of NCode.Coordination and its needs.
- [ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md): the
  key hierarchy that protects every stored secret.
- [Transactional outbox pattern](https://microservices.io/patterns/data/transactional-outbox.html);
  [PostgreSQL `SELECT … FOR UPDATE SKIP LOCKED`](https://www.postgresql.org/docs/current/sql-select.html#SQL-FOR-UPDATE-SHARE).
