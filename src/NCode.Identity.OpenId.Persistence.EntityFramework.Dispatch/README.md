# NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch

The dispatch schema slice of NCode.Identity's Entity Framework persistence: the `DispatchJobs` entity of the outbox
dispatcher, its store with the PostgreSQL claim statement, and the model contributor that adds it to the shared
`OpenIdDbContext`.

## Registration

`builder.AddDispatchEntityFramework()` extends the `IServiceBuilder<StoreManagerLibrary>` that
`AddEntityFrameworkCorePersistence<TDbContext>()` returns, registers the store and the model contributor, and returns
the same builder. The store writes each dispatched job as a row of `DispatchJobs` in the unit of work of its change. Its
claim is one PostgreSQL `UPDATE … FROM (SELECT … FOR UPDATE SKIP LOCKED) … RETURNING` statement on the database's clock:
a drainer takes pending, due rows whose claim is absent or expired, oldest due first, and counts the attempt each claim
starts. Completing, retrying and parking a job match the row's claim token, so a drainer whose claim expired changes
nothing. Parked rows are listed in keyset pages without their payloads, returned to pending with their attempts reset,
or deleted with their payloads, each by the row's identifier and only while it is parked. A row names its tenant, or no
tenant for a job of the platform, and removing a tenant removes its rows. The master key rotation reads the payloads of
an owner's pending and parked rows in keyset pages, and replaces each one only while the row still holds the payload it
read, so a row delivered meanwhile keeps no payload.

## Related Packages

- `NCode.Identity.OpenId.Persistence.EntityFramework` is the framework this slice plugs into.
- `NCode.Identity.Dispatch.Abstractions` holds the `IDispatchJobStore` contract it implements, and
  `NCode.Identity.Dispatch` the outbox dispatcher and drainer that use it.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1052](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1052-entity-framework-persistence-is-a-reusable-framework-that-domain-slices-plug-into.md):
  Entity Framework persistence is a reusable framework that domain slices plug into.
- [ADR-1558](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1558-a-dispatched-job-commits-with-its-change-to-a-database-outbox-that-the-cells-replicas-drain-under-claims.md):
  a dispatched job commits with its change to a database outbox that the cell's replicas drain under claims.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
