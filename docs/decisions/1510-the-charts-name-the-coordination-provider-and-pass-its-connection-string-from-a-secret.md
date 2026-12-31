# 1510. The charts name the coordination provider and pass its connection string from a Secret

- **Status:** Accepted
- **Date:** 2026-12-26
- **Deciders:** NCode Group

## Context

Each host keeps the state every replica sees, such as single-use records, counters, claims and the BFF's sessions, in
NCode.Coordination primitives bound to the provider that `Coordination:Provider` names: `in-process`, the default, which
keeps its promises only while one node runs, or `resp` and `postgresql`, which connect with
`ConnectionStrings:coordination` or with its parts under `CoordinationConnection`
([ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)).
A host cannot count its replicas, so it starts on `in-process` whatever the deployment runs.

The host chart deploys the server and its management console, each a host with replicas of its own, and the directory
chart deploys the global directory
([ADR-1458](1458-the-host-chart-deploys-the-server-and-an-opt-in-management-console-and-refuses-unsafe-releases.md)).
Each chart knows its replica count, so it is the one place that can refuse more than one replica on `in-process`. The
connection carries the server's password, and a chart's values never hold a secret. An operator, such as a Valkey or
PostgreSQL operator, or External Secrets Operator over a managed service, writes the parts of a connection to a Secret
of its own, not a connection string, and a connection string built by hand from them is a second copy of the password
that a rotation leaves behind. A Valkey service that survives the loss of its primary runs Sentinels, which name the
primary of the moment, so its address is no part of a Secret: a client asks the Sentinels for it by the name of the
service they monitor. Such a service in a cluster signs its certificates with a private authority.

## Decision

**Each chart names the coordination provider of each host it deploys, passes a networked provider's connection from a
Secret, as a connection string or as the parts of an operator's Secret, which the host assembles, and refuses a release
whose replicas would not share their coordination state.**

1. **One shape per host.** `coordination` in each chart, and `managementConsole.coordination` for the console, hold
   `provider` (`in-process` by default, `resp` or `postgresql`), `existingSecret`, `connectionStringKey`
   (`connection-string` by default) and `parts`, which names an operator's Secret (`parts.existingSecret`) and the key
   of each part in it (`hostKey`, `host` by default; `portKey`; `databaseKey`; `usernameKey`; `passwordKey`, `password`
   by default), with `parts.caCertificates`, a Secret (`existingSecret`) or a ConfigMap (`existingConfigMap`) whose
   `key` (`ca.crt` by default) holds the authorities that sign the server's certificate, and `parts.sentinel`, the
   Sentinels of a `resp` server: their `addresses` and the `serviceName` they monitor, which are values, since neither
   is a secret, and the `usernameKey` and `passwordKey` of their own credentials in the parts' Secret. The pods receive
   the provider as `Coordination__Provider`, and a networked provider's connection either as
   `ConnectionStrings__coordination`, from a `secretKeyRef` to the key that `connectionStringKey` names in the Secret
   that `existingSecret` names, or as one `CoordinationConnection__*` entry per part whose key is set (`Host`, `Port`,
   `Name`, `Username`, `Password`), each from a `secretKeyRef` to that key of the Secret that `parts.existingSecret`
   names, with the authorities mounted at `/etc/ncode-identity/coordination-ca` and their path as
   `CoordinationConnection__CaCertificatesPath`. With Sentinels, the pods receive `CoordinationConnection__Sentinel__*`
   entries (`Addresses`, `ServiceName`, `Username`, `Password`) in place of `Host` and `Port`.
2. **The host assembles the parts.** `AddIdentityCoordination` reads `ConnectionStrings:coordination` or the
   `CoordinationConnection` section, which binds strictly, and refuses both forms at once, neither, a part the provider
   doesn't take (`Name` for `resp`), an incomplete set (`Host` for `resp` without `Sentinel`; `Host`, `Name`, `Username`
   and `Password` for `postgresql`) and a `Port` outside 1-65535, and refuses either form for `in-process`, which
   connects to nothing; its messages name configuration paths and never a configured value. For `resp` it builds
   StackExchange.Redis `ConfigurationOptions` with TLS and connects the host's own `IConnectionMultiplexer`, which the
   service provider owns and disposes, since a configuration string can't carry a password that holds a comma. For
   `postgresql` it builds the Npgsql connection string with `DbConnectionStringBuilder` and `SSL Mode=VerifyFull`, so a
   password stays a password whatever characters it holds. The assembled connection always uses TLS and verifies the
   server's certificate: both providers refuse a connection without TLS to a server that isn't local, and the parts form
   serves a deployed server. With `CaCertificatesPath`, a PEM file of one or more authorities, the server's certificate
   must chain to one of them alone: Npgsql takes the file as its `Root Certificate`, and the `resp` connection checks
   the name and builds the chain against the file, which it reads on each connection. Without it, the authorities the
   pod trusts apply. An operator signs its server's certificate with an authority of its own, such as a CloudNativePG
   cluster's, which no pod trusts by default. `CoordinationConnection:Sentinel`, for `resp` alone, takes the place of
   `Host` and `Port`: the host refuses it beside either, without `Addresses` or `ServiceName`, or with an address that
   is not a host with an optional port. StackExchange.Redis then asks the Sentinels for the primary and follows a
   failover, and the host verifies each Sentinel's certificate as it does the server's. The Sentinels receive only
   credentials of their own: without them the host sends none, where StackExchange.Redis alone would send the server's.
   StackExchange.Redis connects a connection that may fail to connect to the Sentinels' own addresses, with the server's
   credentials, when they name no primary, so a connection to Sentinels aborts instead. The provider probes its server
   when the host starts, so the host does not start while the Sentinels name no primary.
3. **The provider is one the image registers.** The schema accepts only `in-process`, `resp` and `postgresql`, the
   providers `AddIdentityCoordination` registers, because the charts deploy the published images, which register no
   other.
4. **The chart refuses a release whose coordination cannot work.** Rendering fails for a networked provider with neither
   `existingSecret` nor `parts.existingSecret`, or with both, for either with `in-process`, which connects to nothing,
   for parts without `hostKey` or `parts.sentinel`, for `postgresql` parts without `databaseKey`, `usernameKey` or
   `passwordKey`, for `resp` parts with `databaseKey`, for `parts.caCertificates` in both a Secret and a ConfigMap or
   without `parts.existingSecret`, for `parts.sentinel` without `addresses`, `serviceName` or `parts.existingSecret`,
   for `postgresql` or with `portKey`, and for more than one replica on `in-process`.
5. **The update strategy follows the provider.** On a networked provider a new replica becomes ready before an old one
   stops (`RollingUpdate` with `maxSurge: 1` and `maxUnavailable: 0`). On `in-process` the `Recreate` strategy starts
   the new pod only after the old one has terminated, so two pods never hold coordination state of their own at once.
6. **The console's coordination is its own.** `managementConsole.coordination` never falls back to the server's, so the
   console's sessions stay out of the server's provider and the console's credentials out of the server's pods.

## Options considered

- **One coordination setting for every host of a release.** Rejected: the console would reach the server's records, and
  one Secret would carry both hosts' credentials.
- **A connection string alone.** Rejected: an operator writes parts, not a connection string, so the deployer would
  build one by hand and hold a second copy of the password.
- **A part that turns TLS off.** Rejected: both providers refuse a connection without TLS to a server that isn't local,
  so the part could only fail the host's start.
- **The authority as one more key of the parts' Secret.** Rejected: an operator keeps its authority apart from the
  credentials, as CloudNativePG keeps the `ca.crt` of `<cluster>-ca` out of `<cluster>-app`, so the authority comes from
  a Secret or a ConfigMap of its own, as `directory.caCertificates` does in the host chart.
- **Sentinels through the connection string alone.** Rejected: a connection string has no option for a private
  authority, so a release would find its primary through Sentinels or trust the authority that signs its certificate,
  never both.
- **The Sentinels' addresses as keys of the parts' Secret.** Rejected: no operator writes a list of its Sentinels to a
  Secret, and their addresses are Service names that a deployer knows, not secrets.
- **The server's credentials for Sentinels without their own.** Rejected: the server's password would reach processes
  that never need it, and a release whose Sentinels take that password names its key for them.
- **A connection to Sentinels that retries in the background, as one to a server does.** Rejected: StackExchange.Redis
  then sends the server's credentials to the Sentinels' addresses whenever they name no primary at connect.
- **A networked provider as the default.** Rejected: a single-replica release on `in-process` is a legitimate
  deployment, and it needs no server.
- **Any provider name, passed through.** Rejected: a name the image registers no provider for fails the host's start,
  which the schema refuses before anything is applied.
- **A provider per host and its connection from a Secret, as a connection string or as the parts of an operator's
  Secret, as the database takes them
  ([ADR-1509](1509-the-host-chart-passes-a-postgres-operators-secret-as-the-connections-parts-and-the-host-assembles-the-npgsql-connection.md)),
  checked at render time and at the host's start (chosen).**

## Consequences

- A release of more than one replica runs a Valkey or PostgreSQL server for coordination and names a Secret that holds
  its connection string, or an operator's Secret that holds its parts. Both providers refuse a connection without TLS to
  a server that isn't local, and the connection the host assembles from parts verifies the server's certificate against
  the authorities `parts.caCertificates` names, or against those the pod trusts when it names none.
- The certificate of a server that Sentinels name must name the address they announce for it, so the Sentinels announce
  host names, or the certificate names IP addresses.
- A rotated password reaches the pods when they restart, because a `secretKeyRef` is read as a container starts.
- A single-replica release has downtime on each update.
- The `Host chart` and `Directory chart` workflows render each provider and each form of its connection and refuse each
  release above, and `NCode.Identity.Coordination.Tests` checks each form the host resolves and refuses.
  `NCode.Identity.Coordination.EndToEnd.Tests` follows a Sentinel failover over TLS that a private authority signs.

## References

- [ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md):
  the hosts compose NCode.Coordination through one package that binds the configured provider
- [ADR-1458](1458-the-host-chart-deploys-the-server-and-an-opt-in-management-console-and-refuses-unsafe-releases.md):
  the host chart refuses unsafe releases
- [ADR-1509](1509-the-host-chart-passes-a-postgres-operators-secret-as-the-connections-parts-and-the-host-assembles-the-npgsql-connection.md):
  the database's connection parts
- Issue [#1204](https://github.com/NCodeGroup/Identity/issues/1204)
- `charts/ncode-identity-host`, `charts/ncode-identity-directory`,
  `src/NCode.Identity.Coordination/CoordinationConnection.cs`
