# 1510. The charts name the coordination provider and pass its connection string from a Secret

- **Status:** Accepted
- **Date:** 2026-12-26
- **Deciders:** NCode Group

## Context

Each host keeps the state every replica sees, such as single-use records, counters, claims and the BFF's sessions, in
NCode.Coordination primitives bound to the provider that `Coordination:Provider` names: `in-process`, the default, which
keeps its promises only while one node runs, or `resp` and `postgresql`, which connect with
`ConnectionStrings:coordination`
([ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)).
A host cannot count its replicas, so it starts on `in-process` whatever the deployment runs.

The host chart deploys the server and its management console, each a host with replicas of its own, and the directory
chart deploys the global directory
([ADR-1458](1458-the-host-chart-deploys-the-server-and-an-opt-in-management-console-and-refuses-unsafe-releases.md)).
Each chart knows its replica count, so it is the one place that can refuse more than one replica on `in-process`. The
connection string carries the server's password, and a chart's values never hold a secret.

## Decision

**Each chart names the coordination provider of each host it deploys, passes a networked provider's connection string
from a Secret, and refuses a release whose replicas would not share their coordination state.**

1. **One shape per host.** `coordination` in each chart, and `managementConsole.coordination` for the console, hold
   `provider` (`in-process` by default, `resp` or `postgresql`), `existingSecret` and `connectionStringKey`
   (`connection-string` by default). The pods receive the provider as `Coordination__Provider`, and a networked
   provider's connection string as `ConnectionStrings__coordination`, from a `secretKeyRef` to the key that
   `connectionStringKey` names in the Secret that `existingSecret` names.
2. **The provider is one the image registers.** The schema accepts only `in-process`, `resp` and `postgresql`, the
   providers `AddIdentityCoordination` registers, because the charts deploy the published images, which register no
   other.
3. **The chart refuses a release whose coordination cannot work.** Rendering fails for a networked provider without
   `existingSecret`, for an `existingSecret` with `in-process`, which connects to nothing, and for more than one replica
   on `in-process`.
4. **The update strategy follows the provider.** On a networked provider a new replica becomes ready before an old one
   stops (`RollingUpdate` with `maxSurge: 1` and `maxUnavailable: 0`). On `in-process` the `Recreate` strategy starts
   the new pod only after the old one has terminated, so two pods never hold coordination state of their own at once.
5. **The console's coordination is its own.** `managementConsole.coordination` never falls back to the server's, so the
   console's sessions stay out of the server's provider and the console's credentials out of the server's pods.

## Options considered

- **One coordination setting for every host of a release.** Rejected: the console would reach the server's records, and
  one Secret would carry both hosts' credentials.
- **The parts of an operator's Secret, as the database takes them
  ([ADR-1509](1509-the-host-chart-passes-a-postgres-operators-secret-as-the-connections-parts-and-the-host-assembles-the-npgsql-connection.md)).**
  Rejected: the hosts read the coordination connection only as `ConnectionStrings:coordination` and assemble none from
  parts.
- **A networked provider as the default.** Rejected: a single-replica release on `in-process` is a legitimate
  deployment, and it needs no server.
- **Any provider name, passed through.** Rejected: a name the image registers no provider for fails the host's start,
  which the schema refuses before anything is applied.
- **A provider and a connection-string Secret per host, checked at render time (chosen).**

## Consequences

- A release of more than one replica runs a Valkey or PostgreSQL server for coordination and names a Secret that holds
  its connection string. Both providers refuse a connection without TLS to a server that isn't local.
- A rotated password reaches the pods when they restart, because a `secretKeyRef` is read as a container starts.
- A single-replica release has downtime on each update.
- The `Host chart` and `Directory chart` workflows render each provider and refuse each release above.

## References

- [ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md):
  the hosts compose NCode.Coordination through one package that binds the configured provider
- [ADR-1458](1458-the-host-chart-deploys-the-server-and-an-opt-in-management-console-and-refuses-unsafe-releases.md):
  the host chart refuses unsafe releases
- [ADR-1509](1509-the-host-chart-passes-a-postgres-operators-secret-as-the-connections-parts-and-the-host-assembles-the-npgsql-connection.md):
  the database's connection parts
- Issue [#1204](https://github.com/NCodeGroup/Identity/issues/1204)
- `charts/ncode-identity-host`, `charts/ncode-identity-directory`
