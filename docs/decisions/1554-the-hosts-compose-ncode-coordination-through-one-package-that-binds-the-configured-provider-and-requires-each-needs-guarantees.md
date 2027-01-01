# 1554. The hosts compose NCode.Coordination through one package that binds the configured provider and requires each need's guarantees

- **Status:** Accepted
- **Date:** 2026-12-24
- **Deciders:** NCode Group

## Context

Any replica of a deployment may serve the next request
([ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md)), so some state must be
one set that every replica sees.

Three checks of the OP, those of DPoP
([ADR-1097](1097-access-tokens-are-sender-constrained-by-dpop-or-mutual-tls-through-one-proof-of-possession-seam.md))
and of JWT client authentication
([ADR-1102](1102-a-client-authenticates-with-a-single-use-jwt-assertion-signed-by-its-key-or-its-secret.md)), need a
record that survives a change of replica:

- a server-issued DPoP nonce must be recognized by whichever replica receives the proof that echoes it
  ([RFC 9449](https://www.rfc-editor.org/rfc/rfc9449) §8);
- a DPoP proof must not be accepted twice (RFC 9449 §11.1);
- a client-authentication assertion (`private_key_jwt`, `client_secret_jwt`) must not be accepted twice
  ([RFC 7523](https://www.rfc-editor.org/rfc/rfc7523) §3, OpenID Connect Core §9).

The backend-for-frontend ([design](../backend-for-frontend.md)) keeps its state on the server and needs three more: a
login transaction taken exactly once, a session updated by compare-and-swap whose expiry slides with activity, and a
session found by the OP's `sid` or `sub` claim. Rate limits and attempt limits need counters every replica adds to, and
a periodic pass needs one replica to run each interval's work.

NCode.Coordination, which NCodeGroup/Coordination publishes, gives a host primitives such as occurrences, records, sets,
leases, counters, claims and notifications over the provider it binds them to, and checks at start that each binding
keeps the guarantees the host requires
([composition](https://github.com/NCodeGroup/Coordination/blob/v0.36.0/docs/designs/coordination.md#d16-composition),
[hosting](https://github.com/NCodeGroup/Coordination/blob/v0.36.0/docs/designs/coordination.md#d21-hosting)).

The forces on the design:

- **A single-use check is an atomic add-if-absent.** `IDistributedCache` has only get and set, so a replay store built
  on it reads and then writes: two concurrent presentations of one proof or assertion could both be accepted, on one
  replica or on two that share a store. It has no atomic take and no compare-and-swap either.
- **A shared store needs keys built for it.** Request-supplied values joined with `:` are ambiguous (`("a:b", "c")` and
  `("a", "b:c")` meet) and unbounded in length, and a key that names no tenant collides across the tenants that share
  the store.
- **A library must not choose the host's services.** Registering an `IDistributedCache` from a library decides that
  service for the host and every other consumer of it.
- **A single replica is a legitimate production deployment**, and a replica cannot know how many replicas run.
- **Three hosts need the same composition**, and a host's `Program.cs` holds no branching
  ([csharp-hosts](../../.github/instructions/csharp-hosts.instructions.md)).

## Decision

**`NCode.Identity.Coordination` holds `AddIdentityCoordination(configuration, cluster)`, which binds every primitive to
the provider configuration names, requires each of NCode.Identity's needs' guarantees, and holds one coordination
session for the host's lifetime; each host calls it once, and every state that every replica must see is a
NCode.Coordination primitive.**

1. **One composition package and the libraries' helpers.** `NCode.Identity.Coordination` references
   `NCode.Coordination`, `NCode.Coordination.Hosting`, `NCode.Coordination.Resp` and `NCode.Coordination.PostgreSql` at
   one release, and only the hosts reference it. `NCode.Identity.Coordination.Abstractions`, its abstractions half
   ([ADR-1500](1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)),
   holds the helpers the libraries share over `NCode.Coordination.Abstractions` and its hosting options:
   `CoordinationKeys`, which builds a key from a purpose and the digest of its components, `CoordinationKeyspaces`,
   which names a tenant's keyspace, and `PeriodicPassClaims`, which claims a periodic pass's window. A library takes the
   primitives' services from `NCode.Coordination.Abstractions` and registers none of them, and no library registers an
   `IDistributedCache`.
2. **The provider is configuration.** `Coordination:Provider` names the one provider every primitive is bound to:
   `in-process`, the default, which keeps its promises only while one node runs and so declares a single node; `resp`;
   or `postgresql`. The networked providers connect with `ConnectionStrings:coordination`, or with its parts under
   `CoordinationConnection`, which the package assembles into a connection that uses TLS
   ([ADR-1510](1510-the-charts-name-the-coordination-provider-and-pass-its-connection-string-from-a-secret.md)), and
   registration fails when neither form is configured or both are, and when `in-process` has either. Any other name is
   bound as given, for a provider the host registers itself through `AddCoordination`
   ([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)).
3. **Each need is a requirement.** `IdentityCoordinationNeeds` lists one `FeatureRequirement` per kind of use, named
   `identity.<use>`, with the primitive it uses and the guarantees it relies on: linearizable until failover on the
   server's clock, or, for change notifications, at-most-once delivery with gap detection. A host whose provider cannot
   keep one fails to start, the requirement named. The needs and their primitives:
   - an occurrence records each key NCode.Jose's `IReplayCache` adds: a DPoP proof's, a client assertion's, a directory
     assertion's and a management proof's, so of any number of concurrent presentations exactly one is accepted;
   - a record holds a DPoP nonce, a login transaction, an email code, a pending enrollment of a second factor, a
     session's recent proof of its end user
     ([ADR-1566](1566-a-second-factor-is-a-registered-kind-that-a-sign-in-asks-for-through-one-seam.md)), a tenant
     transfer key, a BFF session, the guard that creates an audit stream once, a team's settings reconciliation lease,
     and the replay record of a handled logout token, which is looked up at validation and created only once the client
     has handled the token; a record is taken once, or replaced by compare-and-swap on the revision the caller read;
   - records index the BFF's sessions by `sid`, `sub` and client, listed page by page, and a transaction that is atomic
     across partitions writes a session's record with its index entries and removes them together;
   - a lease lets one request refresh a BFF session's tokens, and one replica retire the sessions of a removed or
     re-registered frontend, each released by its holder
     ([ADR-1291](1291-the-bff-refreshes-a-sessions-token-single-flight-under-a-lease-its-winner-releases-by-owner-token.md),
     [ADR-1443](1443-a-bff-session-ends-when-its-frontend-is-removed-or-registered-as-another-client.md));
   - a counter counts rate limits and attempt limits
     ([ADR-1246](1246-rate-limits-are-registered-descriptors-counted-in-shared-coordination-counters.md));
   - a claim lets one replica run each interval's periodic pass
     ([ADR-1223](1223-a-session-that-ends-unused-is-terminated-once-in-the-background.md));
   - a notification announces a committed change to every replica
     ([ADR-1205](1205-replicas-announce-changes-to-each-other-as-coordination-notifications-and-resync-when-they-may-have-missed-one.md)).
4. **The host holds a session.** `Coordination:Host` configures it, bound strictly: `Cluster` defaults to the host's,
   `openid`, `management-console` or `directory`, and `NodeId` and `Address` to the machine name. The `coordination`
   health check, tagged `ready`, reports the host not ready while it holds none.
5. **Keys are tenant-scoped, unambiguous and bounded.** A tenant's records live in the tenant's keyspace, the host's
   cluster with the tenant's identifier as the last segment, and the BFF's in the segment `bff`. A key is the record's
   purpose, `replay` or `dpop-nonce`, and the base64url SHA-256 of its length-prefixed UTF-8 components: the nonce, or
   the one key that NCode.Jose's `IReplayCache` is given, which its caller composes of the values that name the entry,
   such as a proof's key thumbprint and `jti` or a client's identifier and `jti`. NCode.Jose's `IReplayCache` and
   `IDPoPNonceService` take a partition, the tenant's identifier for a tenant's request, to scope the record by tenant.
   A value is opaque bytes: the caller serializes it and encrypts what must not be readable in the provider.
6. **A failure fails closed.** A primitive whose provider cannot answer throws, so a single-use check refuses the proof
   or assertion, the BFF answers `503`, and a session that cannot be read is not treated as absent. A record whose
   expiry is not in the future is not recorded, so the check that depends on it fails closed.
7. **The host does not count its replicas.** The deployment gate (`AddDeploymentSafety`) does not require a networked
   provider, because a replica cannot know how many replicas run and a single-replica production deployment on the
   `in-process` provider is correct.

## Options considered

- **`IDistributedCache` with a Redis provider.** Rejected: the abstraction has no atomic add, take or compare-and-swap,
  so a replay check stays a race across replicas, a login transaction could be redeemed twice and concurrent refreshes
  could overwrite each other; and a library would still choose the host's cache.
- **A store of NCode.Identity's own for each kind of state, with an adapter per backend.** Rejected: every new shared
  record would need its own implementation per backend, and NCode.Identity would carry the guarantees that
  NCode.Coordination already states and checks.
- **Each host composes NCode.Coordination in its `Program.cs`.** Rejected: three hosts would repeat the provider switch
  and the requirements, branching a host file does not hold.
- **A copy of the key and claim helpers in each library.** Rejected: five libraries would each carry the digest and the
  window claim, and a change to one copy would split the keys the others build.
- **The needs' contracts in the abstractions package.** Rejected: the needs are NCode.Coordination's own type, so the
  abstractions package holds only the helpers.
- **Declare each need when its feature uses it.** Rejected: a deployment would learn a release later that its provider
  cannot keep a guarantee.
- **Refusing the in-process provider in a deployment.** Rejected: a single-replica production deployment is legitimate,
  and the server cannot count replicas.
- **Hashing the tenant into the digest.** Rejected: the tenant as the keyspace's last segment lets an operator find or
  remove one tenant's records; tenant identifiers are host labels
  ([ADR-1160](1160-a-tenant-is-named-by-its-creator-validated-by-its-strategy-and-never-reissued.md)), and the digest
  keeps the key unambiguous whatever the tenant contains.
- **One package composing the configured provider and every need's requirement (chosen).**

## Consequences

- Each host starts on the in-process provider unless configured otherwise, as one node; a deployment of more than one
  replica sets `Coordination:Provider` to `resp` or `postgresql`
  ([hosting analysis](../hosting-analysis.md#3-compute-sizing)). With the in-process provider each replica sees only its
  own state.
- A deployment of several replicas works as one: a nonce issued by one replica is recognized by all, of concurrent
  presentations of one DPoP proof or client assertion exactly one is accepted, and the BFF's sessions and login
  transactions are the same on every replica.
- An outage of the provider fails DPoP-bound requests and JWT client authentication closed and makes the replica not
  ready. A provider that loses its data on restart reopens a replay window bounded by the proof and assertion lifetimes.
- The `postgresql` provider creates its schema at start, so its connection's role needs to create one, and it refuses a
  server that runs with `fsync` off. Both networked providers refuse an unencrypted connection to a server that isn't
  local.
- A host's readiness waits on its coordination session.
- Smell: a host that composes NCode.Coordination without `AddIdentityCoordination`, a need a feature relies on that
  `IdentityCoordinationNeeds` does not list, or state every replica must see kept anywhere but a primitive or the
  database.

## References

- [ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md), principle 4: state
  every replica sees lives in the database or a coordination primitive
- [ADR-1097](1097-access-tokens-are-sender-constrained-by-dpop-or-mutual-tls-through-one-proof-of-possession-seam.md)
  and [ADR-1102](1102-a-client-authenticates-with-a-single-use-jwt-assertion-signed-by-its-key-or-its-secret.md): the
  nonce and replay records
- [RFC 9449](https://www.rfc-editor.org/rfc/rfc9449), [RFC 7523](https://www.rfc-editor.org/rfc/rfc7523)
- [Backend for frontend](../backend-for-frontend.md), [hosting analysis](../hosting-analysis.md)
- `src/NCode.Identity.Coordination/` (`DefaultRegistration.cs`, `IdentityCoordinationNeeds.cs`)
