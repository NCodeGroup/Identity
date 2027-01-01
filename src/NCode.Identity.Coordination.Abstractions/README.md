# NCode.Identity.Coordination.Abstractions

The coordination helpers that NCode.Identity's packages share over
[NCode.Coordination](https://github.com/NCodeGroup/Coordination#readme): the key a feature records under, the digest of
the values that identify the record, and the claim of a periodic pass's window, so one node of a cluster runs each pass.

## Usage

- `CoordinationKeys.Create(keyspace, purpose, components)` builds a key whose segments are the purpose and the base64url
  SHA-256 of the length-prefixed UTF-8 components; `CoordinationKeys.ComputeDigest(components)` returns that digest
  alone.
- `CoordinationKeyspaces.ForTenant(hostOptions, tenantId)` builds the keyspace that holds one tenant's records.
- `PeriodicPassClaims.TryClaimAsync(claimService, hostOptions, pass, interval, now, cancellationToken)` claims the
  window of the interval that holds `now` under the host's keyspace, and returns whether this node runs the pass.

## Related Packages

- `NCode.Identity.Coordination` composes NCode.Coordination for NCode.Identity's hosts.
- `NCode.Coordination.Abstractions` and `NCode.Coordination.Hosting` are the NCode.Coordination packages these helpers
  build on.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1554](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md):
  the hosts compose NCode.Coordination through one package that binds the configured provider and requires each need's
  guarantees.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
