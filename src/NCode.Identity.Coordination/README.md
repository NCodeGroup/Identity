# NCode.Identity.Coordination

The [NCode.Coordination](https://github.com/NCodeGroup/Coordination#readme) composition of NCode.Identity's hosts: it
binds every primitive to the provider that configuration names, requires the guarantees each of NCode.Identity's needs
relies on, so a host's start fails when the provider cannot keep one, and holds one coordination session for the host's
lifetime.

## Registration

`services.AddIdentityCoordination(configuration, cluster)` registers the composition on a host:

- `Coordination:Provider` names the provider: `in-process`, the default, for one node; `resp`; `postgresql`; or a
  provider the host registers itself through `AddCoordination`.
- `ConnectionStrings:coordination` is the `resp` and `postgresql` providers' connection string. The
  `CoordinationConnection` section holds its parts instead, the values an operator writes to its Secret: `Host`, `Port`,
  `Username`, `Password` and, for `postgresql` alone, `Name`, the database. The host assembles the parts into a
  connection that uses TLS and verifies the server's certificate, against only the authorities in the PEM file that
  `CaCertificatesPath` names when it is set, and a password keeps every character it holds. For `resp`, the `Sentinel`
  section finds the server through the Sentinels that monitor it, in place of `Host` and `Port`: `Addresses`, a list of
  their hosts and ports, `ServiceName`, the name under which they monitor the server, and their own `Username` and
  `Password`, without which the host sends them no credentials.
- `Coordination:Host` configures the session: `Cluster` defaults to `cluster`, `NodeId` and `Address` to the machine
  name. The `coordination` health check, tagged `ready`, reports the host not ready while it holds no session.

## Related Packages

- `NCode.Coordination`, `NCode.Coordination.Hosting`, `NCode.Coordination.Resp` and `NCode.Coordination.PostgreSql` are
  the NCode.Coordination packages this package composes.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1554](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md):
  the hosts compose NCode.Coordination through one package that binds the configured provider and requires each need's
  guarantees.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
