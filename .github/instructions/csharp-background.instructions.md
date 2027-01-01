---
description: "NCode.Identity C# conventions for hosted services, background passes, state every replica shares and guarded outbound calls."
applyTo: "src/NCode.Identity.Coordination*/**/*.cs,src/NCode.Identity.Dispatch*/**/*.cs,src/NCode.Identity.Events/**/*.cs,src/**/Coordination/**/*.cs,src/**/OutboundHttp/**/*.cs,src/**/Hosting/**/*.cs,src/**/*Service.cs,src/**/*Warmup.cs,src/**/*Worker.cs,src/**/*Check.cs,src/**/*Reconcil*.cs,src/**/*ChangedHandler.cs,src/**/*Announcer.cs,src/**/*Limiter.cs,src/**/*Publisher.cs,src/**/*Leases.cs,src/**/*Loader.cs"
---

# C# conventions: background

NCode.Identity's rules for hosted services, background passes, state every replica shares and guarded outbound calls.
They add to [`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and precedence they
share.

## Hosted services and background passes

- 👁 **A background loop treats an `OperationCanceledException` as a failure unless its own stopping token is
  cancelled** — template [Language and Async](csharp.instructions.md#language-and-async) (`JobDispatchWorker`,
  [ADR-1242](../../docs/decisions/1242-deferred-work-runs-through-a-replaceable-job-dispatch-port-with-a-concurrent-in-process-default.md)).
- 👁 **Work proportional to the deployment never runs inside a request.** A pass over every tenant or every client reads
  a settings projection (`GetSettingsPageAsync`, untracked, no secrets) and skips when the change cannot affect it. A
  pass that brings tenants or clients in line with their team's settings is a handler of `ReconcileTeamSettingsCommand`,
  which `TeamSettingsReconciliationService` sends per team and one replica runs in the background whenever the team's
  effective settings change
  ([ADR-1412](../../docs/decisions/1412-a-settings-change-reaches-every-replica-at-once-and-is-reconciled-per-team-against-what-changed.md));
  walk the teams beneath a team only through `ITeamDescendantWalker`, which holds one page of child teams per level, and
  never read a whole subtree into memory
  ([ADR-1426](../../docs/decisions/1426-a-team-can-nest-beneath-a-parent-team-and-its-subtree-is-walked-depth-first.md));
  never put such a pass on the in-process job dispatcher, whose bounded workers it would hold.
- 👁 **A hosted service whose `StopAsync` does work runs it once and never throws** — template
  [Distributed State and Background Work](csharp.instructions.md#distributed-state-and-background-work)
  (`TenantUsageFlushService.StopAsync`,
  [ADR-1199](../../docs/decisions/1199-tenant-usage-is-a-daily-ledger-that-replicas-add-to-once-and-prune-in-batches.md)).
- 👁 **A hosted service that reads the store waits for the platform to be materialized.** It starts from
  `IMaterializedPlatformAccessor.GetPlatformAsync`, public so a package other than the core waits the same way, which
  completes once the replica materializes its platform: `TeamSettingsReconciliationService` materializes it when the
  replica starts and, when that fails because the database may still be migrating, the replica's first request does. An
  integration test that needs a persisted platform document sets `HostApplicationFactory.PersistedPlatformSettings`,
  which `PersistedPlatformSeedService` writes in `StartingAsync`, before any hosted service starts
  ([ADR-1412](../../docs/decisions/1412-a-settings-change-reaches-every-replica-at-once-and-is-reconciled-per-team-against-what-changed.md)).
- 👁 **A start check that needs the platform's protector is a hosted service after the warmup.** `ValidateOnStart` and
  every startup validator run before any hosted service starts, so before `PlatformSecretProtectorWarmup` loads the
  protector; `AddSecretProtection` inserts the warmup first and `DataProtectionKeyRingGate` second, both ahead of Data
  Protection's hosted service
  ([ADR-1247](../../docs/decisions/1247-the-platform-master-key-protects-the-data-protection-ring-and-an-unreadable-key-stops-the-host.md)).
- 👁 **A start step that must precede the warmup runs in `IHostedLifecycleService.StartingAsync`**
  (`DeveloperPlatformMasterKeyPruning`), because every `StartingAsync` runs before any `StartAsync`
  ([ADR-1247](../../docs/decisions/1247-the-platform-master-key-protects-the-data-protection-ring-and-an-unreadable-key-stops-the-host.md)).

## State every replica shares

- 👁 **A change other replicas must observe is announced, not only applied locally.** An in-process cache or
  materialized object is invalidated on every replica through Core's `IChangeNotifier`, with a registered
  `IChangeNotificationHandler` per topic. Apply the change locally first, publish after, and log rather than throw a
  failed publish once the write has committed
  ([ADR-1205](../../docs/decisions/1205-replicas-announce-changes-to-each-other-as-coordination-notifications-and-resync-when-they-may-have-missed-one.md)).
  A handler also implements `HandleResyncAsync`, which the subscriber calls once it subscribes and whenever the
  coordination provider detects a gap: drop or read again everything a lost message on the topic could have made stale.
  When each cached entry records the store revision it was materialized from and every change the topic announces
  commits that revision, the handler revalidates instead: it compares each entry's revision with the store's, evicts
  only what changed, and drops everything only when it cannot read the revisions
  ([ADR-1416](../../docs/decisions/1416-a-replica-that-may-have-missed-announcements-evicts-only-teams-and-tenants-whose-row-changed.md)).
- 👁 **A single-use or freshness check records an occurrence through `IOccurrenceService.TryRecordAsync`, never a
  get-then-set** — template [Concurrency and Shared State](csharp.instructions.md#concurrency-and-shared-state). A
  replay guard (a `jti`) or a server-issued nonce is an atomic add-if-absent in NCode.Coordination, whose configured
  provider is in process for one replica and networked for several. Build the key with `CoordinationKeys.Create` in the
  tenant's keyspace, which names the purpose and hashes the length-prefixed components, and declare the need the feature
  requires
  ([ADR-1554](../../docs/decisions/1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)).
- 👁 **A record every replica must read and update is an `IRecordService` record, and a lookup by an attribute is an
  `ISetService` set.** Take a single-use record with `TakeAsync`, never a read then a delete. Update a record with
  `CompareAndSwapAsync`, naming the revision you read; on a conflict reload the record rather than overwrite it. The
  value is opaque bytes the caller serializes, and encrypts when it holds secrets. Keep a set's members and their
  records on the same expiry, and remove both. A provider failure throws `CoordinationException`, and the caller fails
  closed. See
  [ADR-1554](../../docs/decisions/1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md).
- 👁 **A count every replica must agree on increments an `ICounterService` counter, never a get-then-set.** A counter is
  incremented with the atomic `IncrementAsync`, which starts a counter for one fixed window, or, for the limits of a
  rate-limit stage, with `IncrementBatchAsync` in batches of at most `CoordinationLimits.MaxBatchIncrements`; a read
  followed by a write loses concurrent requests. A count that belongs to one `IRecordService` record and ends with it,
  such as the guesses at a one-time code, is a member of that record instead, counted with `CompareAndSwapAsync` before
  the guess is judged. Read a counter this request does not add to (the previous window) with `ReadAsync`. Count what is
  requested, not what later succeeds: counting only an outcome needs a read before the work and an increment after it. A
  rate limit or quota is a `RateLimitDescriptor` registered through `ICollectionDataSource<RateLimitDescriptor>` for the
  surfaces it counts and judged by `IRequestRateLimiter.AcquireAsync` at its stage with the request's `RateLimitScope`,
  which counts the stage's limits in batches; a limit a tenant sets is a `TenantRateLimit` beside its descriptor; never
  call the counter service for a limit from an endpoint. See
  [ADR-1246](../../docs/decisions/1246-rate-limits-are-registered-descriptors-counted-in-shared-coordination-counters.md)
  and
  [ADR-1198](../../docs/decisions/1198-a-daily-quota-counts-a-utc-day-and-a-tier-may-admit-a-bounded-billed-overage.md).

## Outbound calls and shared objects

- 👁 **A fetch of a URL a tenant or certificate supplies uses a named client whose primary handler has the
  `IOutboundHttpForgeryGuard` connect callback, and the platform `X509Chain` retrieves nothing.** Use
  `RevocationMode.NoCheck` and `DisableCertificateDownloads`; revocation goes through
  `IClientCertificateRevocationChecker`. See
  [ADR-1315](../../docs/decisions/1315-calls-to-caller-supplied-urls-share-one-guarded-bounded-client-and-one-single-flight-helper.md),
  [ADR-1173](../../docs/decisions/1173-a-mutual-tls-client-is-authenticated-by-its-registered-certificate-chained-to-configured-trust-anchors.md)
  and
  [ADR-1400](../../docs/decisions/1400-client-certificate-revocation-is-checked-by-configured-sources-under-the-clients-revocation-mode.md).
- 👁 **A retrieval that concurrent requests share runs once, on its own terms** — template
  [Outbound Calls](csharp.instructions.md#outbound-calls); it also takes its own copy of any disposable input a caller
  owns, such as a chain's certificates (`DefaultClientCertificateRevocationChecker`,
  [ADR-1400](../../docs/decisions/1400-client-certificate-revocation-is-checked-by-configured-sources-under-the-clients-revocation-mode.md)).
- 👁 **A long-lived object owns a concurrent property bag, and an operation layers a child over its owner's.** An object
  that many requests share, such as the platform, a team or a tenant, holds a `ConcurrentPropertyBagDictionary` it
  clones from its parent's bag when it is created. An operation, and an object that serves one operation such as an
  `OpenIdContext` or an `OpenIdClient`, takes `CreateChild()` of its owner's bag, and a factory runs its own calls on a
  child of the bag it is given and never stores that bag in what it creates. An operation with nothing to inherit starts
  from `new PropertyBagDictionary()`; no code constructs a bag through `IPropertyBagFactory` or `PropertyBagFactory`,
  which `BannedSymbols.PropertyBag.txt` bans. See
  [ADR-1518](../../docs/decisions/1518-a-long-lived-openid-object-owns-a-concurrent-property-bag-and-an-operation-layers-a-child-over-its-owners.md).
