# NCode.Identity.Dispatch.Abstractions

The contracts of NCode.Identity's background jobs: the job dispatcher port (`IJobDispatcher`), which dispatches a job
alone or in the unit of work of the change it follows, the job (`IDispatchJob`) and its handler, the registered job
kinds (`DispatchJobKind`, `DispatchJobKindOptions`, `IDispatchJobKindRegistry`), the store of dispatched jobs
(`IDispatchJobStore`, `DispatchJobRecord`), the protector of their payloads (`IDispatchPayloadProtector`), the dispatch
context and options, the drain contracts (`DispatchJobClaim`, `ClaimedDispatchJob`, `DispatchJobFailure`), the owner of
a job (`IDispatchJobOwnerContext`), the runner of a claimed job (`IDispatchJobRunner`), and the `DispatchLibrary`
marker. A durable or distributed backend implements `IJobDispatcher`.

## Registration

`services.AddDispatchJobHandler<TJob, THandler>("kind-name")` registers a job type under a stable kind name with its
handler, and its `configureOptions` sets the kind's timeout and concurrency descriptor; `AddDispatchJobKind<TJob>`
registers a kind without a handler. A package registers the kinds of the jobs it produces, so the vocabulary of kinds is
open. A kind name is lowercase ASCII letters and digits in words joined by `.` or `-`, starting with a letter, and a
name that another job type holds, or a job type registered under another name, throws. `AddDispatchServices()` from
`NCode.Identity.Dispatch` registers the `IDispatchJobKindRegistry` that finds the kinds and mints the marker, and no
dispatcher by itself: `AddOutboxJobDispatcher()` registers the durable outbox dispatcher, and
`AddInProcessJobDispatcher()` the in-process dispatcher for a composition without a store.

## Dispatching

`DispatchAsync(job, options, cancellationToken)` dispatches a job that has no change of its own.
`DispatchAsync(unitOfWork, job, options, cancellationToken)` enlists the job in the caller's `IStoreManager`, so the job
runs only once that unit of work's `SaveChangesAsync` commits, and never when it does not. Both refuse a job whose type
no kind names.

## Related Packages

- `NCode.Identity.Dispatch` is the implementation, with the outbox dispatcher and the in-process dispatcher.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1242](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1242-deferred-work-runs-through-a-replaceable-job-dispatch-port-with-a-concurrent-in-process-default.md):
  deferred work runs through a replaceable job dispatch port.
- [ADR-1558](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1558-a-dispatched-job-commits-with-its-change-to-a-database-outbox-that-the-cells-replicas-drain-under-claims.md):
  a dispatched job is a registered kind that commits with its change.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
