---
description: "NCode.Identity C# conventions for Entity Framework Core models, stores, migrations and stored documents."
applyTo: "src/NCode.Identity.*Persistence*/**/*.cs,src/**/Stores/**/*.cs,src/**/*Store.cs,hosts/*Database/**/*.cs,hosts/*MigrationService/**/*.cs,hosts/*GlobalDirectory.Host/**/*.cs"
---

# C# conventions: persistence

NCode.Identity's rules for Entity Framework Core models, stores, migrations and stored documents. They add to
[`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and precedence they share.

- 👁 **A persisted-at-rest payload is a schema-versioned envelope, and a stored document that lacks what the serving
  code writes fails closed** — template [Serialized and Stored Data](csharp.instructions.md#serialized-and-stored-data)
  and
  [project-template ADR-0108](../../docs/decisions/project-template/0108-persisted-documents-are-versioned-and-additive.md).
  A domain payload serialized into a stored JSON blob (the `PersistedGrant<TPayload>.Payload` path, the global
  directory's team and platform documents, and the root keys of a cell's team row) is written through
  `IPersistedPayloadSerializer` (`NCode.Identity.Json`, registered by `AddPersistedPayloadSerializer()`), not a bare
  `JsonSerializer` call, and its members never begin with `$`. A stored document that lacks what the serving code writes
  — the envelope, or a member the serving code always sets — is malformed: the reader throws rather than supplying a
  default or a fallback
  ([ADR-1395](../../docs/decisions/1395-grant-payloads-have-one-versioned-serializer-and-a-stored-record-missing-written-members-fails-closed.md)).
  A long-lived payload that is rewritten in place (`UpdatePayloadAsync`) carries a `[JsonExtensionData]` bag so a
  read-modify-write never drops a member it does not model. Until the first stable release
  ([#535](https://github.com/NCodeGroup/Identity/issues/535)), a member the serving code always writes is `required`;
  from it, a non-additive change bumps `[PersistedPayloadVersion(N)]` on the payload and ships one
  `FromVersion → FromVersion + 1` `IPersistedPayloadUpcaster`.
- 👁 **An evolving set of optional selection criteria is a DTO, not positional parameters** — template
  [Public API](csharp.instructions.md#public-api): `GrantFilter`, and the shared `PageRequest` that every store's paged
  read takes
  ([ADR-1080](../../docs/decisions/1080-filtered-reads-are-intent-named-store-methods-and-growing-criteria-are-init-only-dtos.md)).
- 👁 **A store reports a lost optimistic-concurrency race as `StoreConcurrencyException`, never an Entity Framework
  type.** `IStoreManager.SaveChangesAsync` and a store's own concurrency-token check throw it, so no caller references
  Entity Framework to handle a lost race, and a single-use spend that loses is answered as a second spend. A management
  endpoint never catches it: the management route group's `StoreConcurrencyEndpointFilter` answers it `412`. See
  [ADR-1012](../../docs/decisions/1012-concurrency-tokens-are-interceptor-managed-and-a-lost-race-surfaces-as-a-store-neutral-exception.md)
  and [ADR-1483](../../docs/decisions/1483-every-management-error-is-a-problem-document-that-its-route-declares.md).
- ✅ **A query that reads across tenants says why, runs only in an unscoped scope, and its caller opens one.** Every
  `IgnoreQueryFilters()` call from `Microsoft.EntityFrameworkCore` carries a `// Cross-tenant: <why>` comment on the
  line directly above the line that holds the call: above its statement, or above its `.IgnoreQueryFilters()` line in a
  fluent chain. The public store method that holds the call first calls `OpenIdDbContext.EnsureUnscoped`, which throws
  outside an unscoped scope, because row-level security filters the query by the session's tenant although it ignores
  the query filter. Its caller opens `IAmbientTenantAccessor.BeginUnscoped(reason)` around exactly that call, and around
  the save of a removal it stages, and a read that stays within one tenant runs in `BeginScope(tenantId)` instead of
  ignoring the filter. `NCID0004`, from `analyzers/NCode.Identity.Analyzers`, fails the build of every project on a call
  without that comment, and skips an assembly whose name ends in `.Tests` or `.TestSupport`
  ([ADR-1018](../../docs/decisions/1018-tenant-selection-is-shared-and-tenant-bound-rows-are-scoped-at-the-persistence-layer.md)).
- ✅ **Every stored row is keyed by a UUIDv7 minted in-process, and the key never reaches a caller.** An entity's key is
  a `Guid Id` marked `[Key, SurrogateKey]`, and every foreign key to it is a `Guid`, never a `long`, an `int` or a
  database-generated key. A store mints a key with `BaseStore.NextId()`, a store outside `BaseStore` with its injected
  `ISurrogateKeyGenerator`, and the `[SurrogateKey]` convention mints one for an entity added without it. A keyset
  cursor carries a key only through `IPageCursorProtector` (`EncodeCursor` and `DecodeCursor` in `BaseStore`,
  `ProtectKey` and `UnprotectKey` outside it), and a store or a listing that a text identifier orders carries it through
  `ProtectText` and `UnprotectText`, never in clear. `NCID0005`, from `analyzers/NCode.Identity.Analyzers`, fails the
  build on a `Guid` member of a public type in a `Contracts` or `DataContracts` namespace; a `Guid` that is a public
  identifier by design carries a `[SuppressMessage("Design", "NCID0005", Justification = "...")]` that says so
  ([ADR-1517](../../docs/decisions/1517-internal-surrogate-keys-are-uuidv7-minted-in-process-behind-one-seam-and-never-reach-a-caller.md)).
- 👁 **A write that a background loop retries is idempotent** — template
  [Concurrency and Shared State](csharp.instructions.md#concurrency-and-shared-state): the usage ledger's per-replica
  batch checkpoint
  ([ADR-1199](../../docs/decisions/1199-tenant-usage-is-a-daily-ledger-that-replicas-add-to-once-and-prune-in-batches.md)).
- 👁 **Deleting an owner removes what it owns, in the same unit of work, through the change tracker.** A client's
  removal takes its secrets, client grants, consents and grants; a client's or a resource server's removal also takes
  the role assignments at its node, ownership included; a connection's takes its secrets; a tenant's takes every
  `ISupportTenantEntity` row of the model and every `ISupportOptionalTenantEntity` row that names it, so an entity a
  package contributes is erased with its tenant. Foreign keys stay `Restrict`. See
  [ADR-1212](../../docs/decisions/1212-deleting-a-client-resource-server-principal-or-tenant-removes-what-it-owns.md).
- 👁 **An Entity Framework store issues no `ExecuteUpdate`/`ExecuteDelete`.** EF InMemory, the hermetic host's provider,
  does not support them, and they bypass the concurrency-token interceptor; a bulk removal stages a bounded batch and
  its caller saves each batch as one unit of work (`ITenantUsageStore.RemoveBeforeAsync`,
  [ADR-1199](../../docs/decisions/1199-tenant-usage-is-a-daily-ledger-that-replicas-add-to-once-and-prune-in-batches.md);
  `IGrantStore.RemoveEndedBeforeAsync`,
  [ADR-1218](../../docs/decisions/1218-ended-grants-are-removed-after-a-retention-period-in-bounded-batches.md)). A
  batch whose delete loses a row to another writer, such as another replica's prune or a tenant's retirement, counts as
  progress, so the prune reads the next batch instead of failing — template
  [Distributed State and Background Work](csharp.instructions.md#distributed-state-and-background-work)
  (`GrantPruneService`; `TenantMoveOfferPruneService`, the directory's prune of tenant move offers,
  [ADR-1514](../../docs/decisions/1514-a-tenant-moves-between-cells-of-one-region-through-an-encrypted-export-and-import.md)).
- ✅ **An EF Core model change re-scaffolds its context's `InitialCreate`.** Until the first stable release
  ([#535](https://github.com/NCodeGroup/Identity/issues/535)), each host context has one migration, `InitialCreate`,
  which creates its whole model and changes no data: `OpenIdDbContext` in `Migrations/OpenId` and
  `DeveloperDataProtectionDbContext` in `Migrations/DeveloperDataProtection` of `NCode.Identity.OpenId.Host.Database`,
  and `DirectoryDbContext` in `Migrations/Directory` of `NCode.Identity.OpenId.GlobalDirectory.Host`. Any edit to an
  entity, an `IEntityTypeConfiguration`, or a model contributor that changes a host context model deletes that context's
  migration, designer file and model snapshot from its folder and scaffolds them again with
  `dotnet ef migrations add InitialCreate --project hosts/NCode.Identity.OpenId.Host.Database --startup-project hosts/NCode.Identity.OpenId.Host.Database --context OpenIdDbContext --output-dir Migrations/OpenId`
  (`--context DeveloperDataProtectionDbContext --output-dir Migrations/DeveloperDataProtection` for the other context);
  the database project carries the design-time factories, so it is both the project and the startup project. Build the
  project the scaffold command names before you delete the context's migration files, so a failed
  `dotnet ef migrations add` doesn't leave the folder empty. The directory's context is scaffolded with
  `dotnet ef migrations add InitialCreate --project hosts/NCode.Identity.OpenId.GlobalDirectory.Host --startup-project hosts/NCode.Identity.OpenId.GlobalDirectory.Host --context DirectoryDbContext --output-dir Migrations/Directory`,
  because the directory host carries its own design-time factory. No migration carries raw SQL or seed-data changes:
  `InitialCreateTests` fails a cell context that holds any migration but `InitialCreate`, and a migration that changes
  data, and `DirectoryInitialCreateTests` holds the directory's context to the same rule. The Definition of Done runs
  `dotnet ef migrations has-pending-model-changes` for the three contexts and fails on un-migrated model drift, so it is
  caught pre-push and in CI, not at runtime. The dev database is Postgres applied by the migration worker, so migrations
  are authoritative. A re-scaffold gives `InitialCreate` a fresh identifier, which the migration worker cannot apply
  over a schema another identifier created; `build/dev-db-reset.ps1` resets the local database.
  `dotnet ef migrations add` writes its files with a UTF-8 BOM; the repository's files are BOM-less (`charset = utf-8`),
  so strip the BOM from every generated file. See
  [ADR-1073](../../docs/decisions/1073-one-postgresql-database-holds-the-hosts-schema-and-key-ring-migrated-by-a-worker-and-drift-checked.md)
  and
  [ADR-1180](../../docs/decisions/1180-each-host-contexts-migrations-run-before-the-rollout-and-only-expand-the-schema.md).
- ✅ **Every migration passes the expand-and-contract gate** — template
  [Entity Framework Core](csharp.instructions.md#entity-framework-core). `ExpandOnlyRule.Check`, in the test-support
  project `NCode.Identity.Persistence.TestSupport`, judges every migration of the cell's two contexts in
  `HostMigrationExpandOnlyTests` and of the directory's context in `DirectoryInitialCreateTests`, which fail a
  contracting or unclassified migration in the Definition of Done. Until the first stable release the gate judges the
  `InitialCreate` migrations, which pass it unmarked because every constraint sits on a table they create. From the
  first stable release, when each context's `InitialCreate` becomes the baseline, a model change adds a migration that
  keeps the previous release working: a foreign key that restricts deleting rows of an existing table tightens it too;
  raw SQL and seed-data changes carry `[ExpandMigration("why")]` (the previous release still reads every row they write,
  with the same meaning or a restriction this release applies too) or `[ContractMigration("why")]` (it fails on, or
  loses, a value it reads), the markers of `NCode.Identity.Persistence.Abstractions`; and a deliberate contract step
  ships a release after its expansion. Hand-written code in `NCode.Identity.OpenId.Host.Database` stays outside
  `Migrations/`, which `.editorconfig` treats as generated code. See
  [ADR-1180](../../docs/decisions/1180-each-host-contexts-migrations-run-before-the-rollout-and-only-expand-the-schema.md).
- ✅ **Raw SQL in the EF model quotes identifiers** — template
  [Entity Framework Core](csharp.instructions.md#entity-framework-core):
  `HasFilter("\"NormalizedDomainName\" IS NOT NULL")`. The schema uses PascalCase, and only applying the migration to
  Postgres catches an unquoted fragment; the drift gate cannot.
- **Push store filtering into the DBMS** — template [Clean Code](csharp.instructions.md#clean-code) and
  [ADR-1080](../../docs/decisions/1080-filtered-reads-are-intent-named-store-methods-and-growing-criteria-are-init-only-dtos.md):
  an intent-named store method (`FindEnabledByScopesAsync`, `GetEnabledIdentifiersAsync`), with `GetPageAsync` kept for
  genuine unfiltered pagination.
- 👁 **A list read whose caller uses no secret answers a projection without one.** The projection, such as
  `ClientSummaryProjection` or `ClientConfigurationProjection`, has no member for the secrets, and its query selects
  none. A projection whose reader shows its secrets' metadata holds that metadata and has no member for a secret's
  value, as `AuditStreamSummaryProjection` and `SecretMetadataProjection` do; a store of an owner of secrets selects the
  second with `SecretProjections.Metadata`. A paged read selects `ProjectionRow<TProjection>` rows and pages them with
  `CoreBaseStore.GetProjectionPageAsync`. A store that owns secrets answers the full DTO from a list read only for a
  reader that uses them, such as the tenant transfer. See
  [ADR-1080](../../docs/decisions/1080-filtered-reads-are-intent-named-store-methods-and-growing-criteria-are-init-only-dtos.md).
- 👁 **A call on a value inside a query is translated by Npgsql too.** The store tests run on SQLite and the server on
  Postgres, and each provider translates its own set of calls: SQLite's translates `string.IndexOf(char)`, and Npgsql's
  fails on it, so a query uses `string.IndexOf(string)`. A test of a query that calls a method on a column also
  translates it with `UseNpgsql` and `ToQueryString`, which connects to nothing, as `SecretMetadataProjectionTests`
  does.
- 👁 **A store that takes an entity from the change tracker loads what it lacks.** The stores of one unit of work share
  one `OpenIdDbContext`, so `GetLocalOrDefault` can answer an entity that another store, or a write that selects its
  rows itself, tracked without the navigations the store maps. `GetEntityOrDefaultAsync` loads each one with
  `LoadReferenceAsync`, `LoadCollectionAsync` or `LoadSecretsAsync` of `CoreBaseStore` before it returns the entity, and
  its test reads the entity after another store tracked it (`ClientStoreTrackedClientTests`).
