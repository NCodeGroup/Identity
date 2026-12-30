# NCode.Identity.Dispatch

Background jobs for NCode.Identity: the dispatch services, the outbox dispatcher, which writes each job to a store in
the unit of work of its change and drains the store on every replica under expiring claims, and the in-process,
self-scheduling job dispatcher for a composition without a store.

## Registration

`services.AddDispatchServices()` returns `IServiceBuilder<DispatchLibrary>`, registers the `IDispatchJobKindRegistry`
that finds the registered job kinds, and registers no dispatcher by itself. `AddInProcessJobDispatcher(options => …)` on
that builder registers the in-process adapter as a default, so a deployment that registered its own `IJobDispatcher`
first, for a durable or distributed backend, keeps it. `services.AddDispatchJobHandler<TJob, THandler>("kind-name")`,
from `NCode.Identity.Dispatch.Abstractions`, registers a job's kind and its handler.

## The Outbox Dispatcher

`AddOutboxJobDispatcher(options => …)` registers the outbox dispatcher, its drainer and its runner. A dispatch protects
the job's payload with `IDispatchPayloadProtector` under the owner `IDispatchJobOwnerContext` names and adds the row to
the unit of work's `IDispatchJobStore`. Each replica's drainer claims up to `MaxConcurrentJobs` due rows of the kinds
its `IDispatchJobRunner` runs (`CanRun`), which by default are the kinds whose handler the node registers, for
`ClaimDuration`, which must exceed the longest job timeout, runs each through the runner, and completes it, retries it
after exponential back-off with full jitter, or parks it; a payload that does not decrypt or deserialize parks its row
at once, and any other failure to read it, such as a key management service that cannot be reached, fails the attempt.
The drainer records each outcome on its own bounded token, so a host that stops as a job ends still records it, and one
job's failure never fails the pass. An `IDispatchCoordinator`, which `AddIdentityCoordination()` registers over
NCode.Coordination, makes the drain fast and fair without holding a job: a wake that follows a commit of jobs ends the
drainers' wait for the next poll, the claims of a node that leaves the cell are released at once instead of after their
expiry, and permits bound the concurrent deliveries of a kind's concurrency key at the limit the kind declares and of
one tenant at `MaxInFlightPerTenant`. A job that finds no permit is due again after `PermitDeferral`, randomized, and
spends no attempt. Without a coordinator, or while its provider is down, the drainers poll, claims expire on their own,
a tenant's jobs are unbounded, and a job whose kind declares a limit waits for a permit. A draining replica reports the
outbox through the `NCode.Identity.Dispatch` meter (`DispatchMetrics.MeterName`): the pending count, the age of the
oldest pending job, the parked count and, by kind, the delivered and failed attempts, and every `PruneInterval` one
replica of the cell, the one whose coordinator claims the interval's window, deletes delivered jobs older than
`DeliveredRetention` in bounded batches. `services.RequireDurableJobDispatcher()` refuses to start a host whose
dispatcher is the in-process adapter.

## The In-Process Dispatcher

The in-process adapter runs each job by its kind: it refuses a job whose type no kind names, and the kind's timeout
bounds each attempt. Its `MaxConcurrentJobs` consumers bound the jobs of every kind together: it doesn't read a kind's
concurrency descriptor, which a dispatcher that drains a shared store of jobs enforces. A job dispatched in a unit of
work is queued only once that unit of work's save commits, and a unit of work that never commits queues nothing. The
queue lives in memory, so a queued job is lost with its process.

## Related Packages

- `NCode.Identity.Dispatch.Abstractions` holds the contracts this package implements.
- `NCode.Identity.Mail` queues each message as a job.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1242](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1242-deferred-work-runs-through-a-replaceable-job-dispatch-port-with-a-concurrent-in-process-default.md):
  deferred work runs through a replaceable job dispatch port with a concurrent in-process default.
- [ADR-1558](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1558-a-dispatched-job-commits-with-its-change-to-a-database-outbox-that-the-cells-replicas-drain-under-claims.md):
  a dispatched job is a registered kind that commits with its change.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
