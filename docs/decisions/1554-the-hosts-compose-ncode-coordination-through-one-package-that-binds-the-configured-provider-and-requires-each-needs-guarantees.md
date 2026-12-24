# 1554. The hosts compose NCode.Coordination through one package that binds the configured provider and requires each need's guarantees

- **Status:** Accepted
- **Date:** 2026-12-24
- **Deciders:** NCode Group

## Context

NCode.Coordination, which NCodeGroup/Coordination publishes, gives a host primitives such as occurrences, records,
leases, counters and notifications over the provider it binds them to, and checks at start that each binding keeps the
guarantees the host requires
([composition](https://github.com/NCodeGroup/Coordination/blob/v0.36.0/docs/designs/coordination.md#d16-composition),
[hosting](https://github.com/NCodeGroup/Coordination/blob/v0.36.0/docs/designs/coordination.md#d21-hosting)).
NCode.Identity's replicated state is the shared-state ports today
([ADR-1164](1164-replicas-share-expiring-keys-values-and-indexes-through-ports-with-in-process-and-valkey-adapters.md)),
which later stories move to the primitives one kind of use at a time. Three hosts need the same composition, and a
host's `Program.cs` holds no branching
([csharp-production §4](../../.github/instructions/csharp-production.instructions.md)).

## Decision

**`NCode.Identity.Coordination` holds `AddIdentityCoordination(configuration, cluster)`, which binds every primitive to
the provider configuration names, requires each of NCode.Identity's needs' guarantees, and holds one coordination
session for the host's lifetime; each host calls it once.**

1. **One package, no pair.** `NCode.Identity.Coordination` references `NCode.Coordination`,
   `NCode.Coordination.Hosting`, `NCode.Coordination.Resp` and `NCode.Coordination.PostgreSql` at one release. Its
   contracts are `NCode.Coordination.Abstractions`, so it has no `.Abstractions` package of its own
   ([ADR-1500](1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)).
   Only the hosts reference it.
2. **The provider is configuration.** `Coordination:Provider` names the one provider every primitive is bound to:
   `in-process`, the default, which keeps its promises only while one node runs and so declares a single node; `resp`;
   or `postgresql`. The networked providers connect with `ConnectionStrings:coordination`, and registration fails when
   it is missing. Any other name is bound as given, for a provider the host registers itself through `AddCoordination`
   ([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)).
3. **Each need is a requirement.** `IdentityCoordinationNeeds` lists one `FeatureRequirement` per kind of use, named
   `identity.<use>`, with the primitive it is to move to and the guarantees it relies on: linearizable until failover on
   the server's clock, or, for change notifications, at-most-once delivery with gap detection. A host whose provider
   cannot keep one fails to start, the requirement named.
4. **The host holds a session.** `Coordination:Host` configures it, bound strictly: `Cluster` defaults to the host's,
   `openid`, `management-console` or `directory`, and `NodeId` and `Address` to the machine name. The `coordination`
   health check, tagged `ready`, reports the host not ready while it holds none.
5. **The shared-state ports stay.** This decision moves no feature: each later story moves one kind of use to its
   primitive and the requirement already declared for it.

## Options considered

- **Each host composes NCode.Coordination in its `Program.cs`.** Rejected: three hosts would repeat the provider switch
  and the requirements, branching a host file does not hold.
- **An `.Abstractions` and implementation pair.** Rejected: the needs are NCode.Coordination's own type.
- **Declare each need when its feature moves.** Rejected: a deployment would learn a release later that its provider
  cannot keep a guarantee.
- **One package composing the configured provider and every need's requirement (chosen).**

## Consequences

- Each host starts on the in-process provider unless configured otherwise, as one node; a deployment of more than one
  replica sets `Coordination:Provider` to `resp` or `postgresql`.
- The `postgresql` provider creates its schema at start, so its connection's role needs to create one, and it refuses a
  server that runs with `fsync` off. Both networked providers refuse an unencrypted connection to a server that isn't
  local.
- A host's readiness waits on its coordination session.
- Smell: a host that composes NCode.Coordination without `AddIdentityCoordination`, or a need a feature relies on that
  `IdentityCoordinationNeeds` does not list.
