# 1510. The host chart passes a Valkey server's address and password as parts from the operator's Secret

- **Status:** Accepted
- **Date:** 2026-11-12
- **Deciders:** NCode Group

## Context

A Valkey operator writes the server's address and password to a Secret of its own, and it writes no connection string. A
chart that takes only a finished connection string leaves two faults for the deployer (issue
[#780](https://github.com/NCodeGroup/Identity/issues/780)):

- **A hand-built copy goes stale.** The deployer assembles a connection string from the operator's parts and stores it
  in the Secret that `valkey.existingSecret` and `managementConsole.valkey.existingSecret` name. That Secret holds a
  second copy of the password, and a rotation by the operator leaves the copy behind.
- **A hand-built copy cannot be declared in GitOps.** The string carries the password, so the deployer cannot commit it,
  and the chart cannot read the operator's Secret at render time, because `lookup` returns nothing under
  `helm template` and Argo CD.

The Postgres connection takes its parts from the operator's Secret
([ADR-1509](1509-the-host-chart-passes-a-postgres-operators-secret-as-the-connections-parts-and-the-host-assembles-the-npgsql-connection.md)).
The Valkey connection takes the same form.

## Decision

**The chart passes each part of the Valkey connection to the pods from the operator's Secret, each as an environment
variable of its own, so the Secret the operator owns stays the only copy of the password.**

1. **Two forms of one connection.** A connection is either a finished connection string, which the pods receive as
   `ConnectionStrings__valkey` from the key that `connectionStringKey` names (`connection-string` by default) in the
   Secret that `existingSecret` names, or the parts of the operator's Secret that `parts.existingSecret` names.
2. **The chart passes the parts as environment variables.** `valkey.parts` and `managementConsole.valkey.parts` each
   name a Secret (`existingSecret`), the keys that hold the host, port, user name and password (`hostKey`, `portKey`,
   `usernameKey`, `passwordKey`), and the boolean `ssl`. The chart renders each part as a `ValkeyConnection__*`
   environment variable from a `secretKeyRef`. The keys of `valkey.parts` default to `host`, `port`, none for the user
   name and `password`. The keys of `managementConsole.valkey.parts` fall back to those of `valkey.parts`.
3. **The chart refuses an unusable release.** It refuses a connection that names both its connection-string Secret and
   its parts Secret, a connection-string Secret without a `connectionStringKey`, and a parts Secret without a host key.
4. **A rotation reaches the pods at the next pod start.** A `secretKeyRef` environment variable is read when a
   container starts, so a password the operator rotates reaches the pods when they restart.

## Options considered

- **Kubernetes `$(VAR)` expansion into a connection string.** Rejected: the expansion splices the password into the
  string as text, and a password with `,` changes the string's meaning.
- **A chart-made Secret copy, through `lookup` or a hook.** Rejected: a copy goes stale when the operator rotates the
  password, and `lookup` returns nothing under `helm template`, so the chart would render differently from how it
  installs.
- **Each part as an environment variable of its own from the operator's Secret.** Chosen: the Secret the operator owns
  stays the only copy, each part reaches the pods as a value of its own, and the chart refuses a mixed or incomplete
  connection at render time.

## Consequences

- No Secret is hand-built for Valkey: a deployer names the operator's Secret, and a deployer without an operator keeps
  the finished-string form in `valkey.existingSecret`.
- TLS to the server is the boolean `ssl`, and anything further arrives through `extraEnv`.
- No host reads `ConnectionStrings:valkey` or the `ValkeyConnection` section: a host connects to its coordination
  provider through `Coordination:Provider` and `ConnectionStrings:coordination`
  ([ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)),
  and having the chart set them is the work of issue [#1204](https://github.com/NCodeGroup/Identity/issues/1204).

## References

- Issue [#780](https://github.com/NCodeGroup/Identity/issues/780)
- [ADR-1509](1509-the-host-chart-passes-a-postgres-operators-secret-as-the-connections-parts-and-the-host-assembles-the-npgsql-connection.md):
  The host chart passes a Postgres operator's Secret as the connection's parts, and the host assembles the Npgsql
  connection
- [ADR-1458](1458-the-host-chart-deploys-the-server-and-an-opt-in-management-console-and-refuses-unsafe-releases.md):
  The host chart deploys the server and an opt-in management console and refuses unsafe releases
- [ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md):
  The hosts compose NCode.Coordination through one package that binds the configured provider and requires each need's
  guarantees
- Issue [#1204](https://github.com/NCodeGroup/Identity/issues/1204)
- `charts/ncode-identity-host`
