# 1035. An end user is one tenant-scoped principal that every authentication entry point resolves to

- **Status:** Accepted
- **Date:** 2026-10-14
- **Deciders:** NCode Group

## Context

Authority, ownership, grants, consents, sessions and usage metering have to name an end user. Keying them on the
upstream `sub` claim fails in three ways:

- A `sub` is unique only per issuer, other token profiles carry the subject elsewhere, and a non-human actor has no
  `sub` at all.
- An externally provided value as the key couples authority to external-identity churn, and contradicts
  [ADR-1014](1014-management-resources-carry-opaque-server-identifiers-and-list-one-keyset-page-at-a-time.md), under
  which every identifier is server-generated and opaque.
- When the same human signs in through a Google login, a username and password and a SAML federation, a model that
  treats each connection identity as the principal counts that human as several actors, so revocation, consent and
  billing split.

A second force is that the principal must be the same value at every place an authenticated caller enters the system. If
one entry point stamped the raw local account identifier into the token `sub` while another stamped the resolved
principal, one human's grants, consent and sessions would be keyed two ways, "revoke everything for this subject" could
not span both, and an internal identifier would leak as the `sub`.

## Decision

**A principal is a server-owned, tenant-scoped entity with an opaque, stable `PrincipalId` that is distinct from the
external identities it authenticates through. Every authentication entry point resolves the caller to that
`PrincipalId`, and `SubjectAuthentication.PrincipalId` is the single authoritative subject.**

### The model

- The human principal, `PersistedFederatedPrincipal` (`IFederatedPrincipalStore`), aggregates many connection
  identities, `PersistedFederatedIdentity` (`IFederatedIdentityStore`). It is the durable twin of `ClaimsPrincipal` and
  `ClaimsIdentity`: a request that carries one identity still resolves to the principal that owns the human's other
  identities.
- An identity carries its own `FederatedIdentityId`, the `ConnectionId` of the connection it signs in through
  ([ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md)), the
  `Subject`, and its principal's `PrincipalId`. The `(ConnectionId, Subject)` natural key is unique per tenant and is
  used only to find an identity, never to identify anything the system owns. An identity may also record the upstream
  `Issuer`, which the `ConnectionIdentity` it was provisioned from gave, for audit and display; it is not part of any
  key.
- A principal references everything else by its `PrincipalId`: role assignments, ownership, grants, consents, sessions
  and metering never hold an external value, so a human counts once.
- Principals and identities are tenant-scoped with the fail-closed tenant filter
  ([ADR-1018](1018-tenant-selection-is-shared-and-tenant-bound-rows-are-scoped-at-the-persistence-layer.md)). Resolution
  runs in the ambient tenant, the `PrincipalId` and the `(ConnectionId, Subject)` key are unique per tenant, and the
  same human in two tenants is two principals.
- "Subject" names only the upstream value and the emitted `sub` claim. The `sub` value is the `PrincipalId` or its
  pairwise projection
  ([ADR-1093](1093-a-pairwise-subject-is-a-one-way-projection-of-the-principal-over-a-verified-sector.md)).

### Resolution

A subject means one of two things, and `IPrincipalResolver` (`DefaultPrincipalResolver`) takes each as an input of its
own, so no caller can have one read as the other.

**The subject of a principal the server issued**, which a session or a token of the tenant carries, goes to
`ResolvePrincipalIdOrDefaultAsync(OpenIdContext, ClaimsPrincipal, IStoreManager, CancellationToken)`. The subject comes
from `OpenIdContext.GetSubjectId`, and the resolver tries two readings in order:

1. An existing `PrincipalId`.
2. The principal of a client acting for itself
   ([ADR-1466](1466-a-client-is-its-own-principal-and-a-machine-client-acts-only-within-its-owning-node.md)), which
   resolves to none while the client is disabled.

It only looks up. A subject that neither reading finds resolves to none, whatever connection claim stands beside it, and
nothing is provisioned for it, so a token that outlives its principal never brings the principal back.

**An identity a connection has just authenticated** goes to
`ResolvePrincipalIdAsync(OpenIdContext, ConnectionIdentity, CancellationToken)`. A `ConnectionIdentity` holds the
`ResolvedConnection`, the `Subject` exactly as the connection issued it, the upstream `Issuer` when there is one, and
the `ClaimsPrincipal` whose claims the linking policy reads. The path that authenticated the identity supplies the
connection; it is never read from a claim. The resolver finds the identity by `(ConnectionId, Subject)` through
`GetByConnectionSubjectAsync` and by nothing else, and provisions the principal and its identity on first sight. It
refuses an identity without a subject and one whose connection is disabled.

The subject is compared verbatim, because a `sub` is a case-sensitive string (OpenID Connect Core 1.0 §2), and it is
never read as a `PrincipalId` or as the principal of a client. A connection chooses its subjects, be it an upstream
provider or a host's own user table behind `ILocalAccountStore` or `IInteractiveCredentialVerifier`, so a connection
that could reach the two readings above would sign its user in as any principal whose identifier it named.

`ResolvePrincipalIdAsync` owns its store unit of work and has no persistence types in its signature, so the
persistence-free interactive package resolves through it.

### Every entry point resolves

- The interactive login resolves the identity its `IInteractiveCredentialVerifier` answers, within the connection the
  end user signs in through, so any pluggable verifier inherits it, and before the session and the cookie exist. The
  cookie's subject claim is the `PrincipalId`, and the session and every later authorization request key on it with a
  single resolution per login. A verifier that answers a principal without a subject breaks its contract, so the sign-in
  throws and creates neither.
- The password grant (`DefaultAuthenticatePasswordGrantHandler`) resolves the local account it verified as an identity
  of the account's connection.
- Every path that authenticates an upstream identity resolves a `ConnectionIdentity` built from the connection and the
  provider's subject
  ([ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md)).
- Bearer and UserInfo re-authentication (`DefaultAuthenticateSubjectHandler`), token exchange and the management
  authorization path (`OwnershipHandler`) look up the subject of a session or a token the server issued.
- A host whose own authentication scheme signs users in resolves a `ConnectionIdentity` itself before it issues its
  session. A principal of such a scheme that names no `PrincipalId` is its own reference: its raw subject stands, and
  nothing is provisioned for it.

### One subject, one accessor

- `SubjectAuthentication.PrincipalId` is the authoritative subject. The `Subject` `ClaimsPrincipal` is raw
  authentication material.
- `SubjectAuthentication.Create` normalizes the raw principal's subject claim to the `PrincipalId` through
  `OpenIdContext.NormalizeSubjectId`, which calls `OpenIdEnvironment.NormalizeSubjectId` and is configured by the
  `OpenIdOptions.NormalizeSubjectId` delegate. The seam is tenant-aware and host-replaceable, so `sub == PrincipalId` at
  every ticket-construction site. No accessor reads the `sub` claim.
- The persisted subject fields (`PersistedGrant.SubjectId`, `GrantEntity.SubjectId`, `CreateSessionRequest.SubjectId`)
  hold the resolved `PrincipalId`.

### Linking

`IFederatedIdentityLinkingPolicy` (`DefaultFederatedIdentityLinkingPolicy`) decides whether a new identity attaches to
an existing principal. The settings are the connection's effective settings, the four `federated_identity_*` settings
that apply at the `connection` scope beneath `tenant`:

- `federated_identity_join_claim` names the claim the join key is read from.
- With `federated_identity_require_verified`, the claim that `federated_identity_verified_claim` names must be `true`,
  or nothing is recorded.
- `federated_identity_explicit_only` records the key but never attaches.

A join key is a value qualified by its kind, `FederatedIdentityJoinKey(Kind, Value)`, and the kind is the name of the
claim the value was read from. The model, `IFederatedIdentityStore.GetByJoinKeyAsync` and the database index carry both,
and a key matches only a key of the same kind, compared ordinally, with an equal value, compared without regard to case.
So a value one connection reads from `employee_id` never matches the same text another connection reads from `email`.
The kinds are an open vocabulary ([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)): a replacement
policy names kinds of its own.

Otherwise a new identity attaches to the principal that owns every existing identity with the same join key. When those
identities belong to several principals, the key singles out none of them, so the new identity attaches to none and gets
a principal of its own, with its key recorded. Two established principals are never merged automatically, because that
is where account-takeover risk concentrates.

By default the join claim is `email`, the verified claim is `email_verified`, verification is required and explicit-only
is off, so a new identity attaches only on a verified email.

## Options considered

- **The upstream `sub` as the principal key.** Rejected: it couples authority to external-identity churn, breaks
  server-owned opaque identifiers and counts each connection as a separate actor.
- **Organization-scoped principals.** Rejected: a human in two organizations duplicates, which is the problem this
  record exists to avoid.
- **A cross-tenant principal.** Rejected: tenant isolation is preferred over a singleton that spans tenants.
- **A join key that is its value alone.** Rejected: connections that join on different claims would share one key space,
  so a value a user can edit at one provider, equal to another person's email address, would draw that person's identity
  to the editor's principal.
- **Attaching to the first of several principals with the key.** Rejected: which one is first says nothing about whose
  the new identity is, and signing in as the wrong one is an account takeover.
- **Explicit-only linking by default.** Rejected: it leaves duplicates until someone links them. Deterministic
  attachment on a verified join key is the default, and explicit-only is a setting.
- **Naming the actor `Subject`.** Rejected: "subject" is the OpenID term for the upstream `sub`, so reusing it for the
  aggregate overloads the word.
- **One input whose subject is tried as a `PrincipalId`, a client's principal and a connection's subject in turn.**
  Rejected: whoever chooses a connection's subjects could then name another user's `PrincipalId` and sign in as that
  user, and a claim beside the subject cannot settle which reading applies, because a session the server issued carries
  the connection claim too.
- **A getter that reads the `sub` claim.** Rejected: a second accessor beside the resolved field would restore a second
  source of truth.
- **A principal per human with many identities, resolved at every entry point (chosen).** One human is one principal per
  tenant, account linking is the native data shape, and the identifier is ours and stable.

## Consequences

- Authority is decoupled from external-identity churn, and one human is one principal, metered once.
- Revocation, consent and sessions span every connection through which the human authenticated.
- A `LocalAccountId` is never the `sub`: the token `sub` is always the opaque principal identifier or its pairwise
  projection.
- A first sign-in writes the principal and its identity at the interactive login, the password grant and every path that
  authenticates an upstream identity, under the same linking policy. Every other path only looks up, so a caller that
  was never provisioned holds no management authority.
- The same human in two tenants has two principals, so cross-tenant correlation does not exist.
- Tests assert that the `sub` is stable and opaque rather than a raw account identifier, and that every entry point
  builds its ticket through `SubjectAuthentication.Create`.

## References

- [ADR-1014](1014-management-resources-carry-opaque-server-identifiers-and-list-one-keyset-page-at-a-time.md): opaque
  server-generated identifiers.
- [ADR-1018](1018-tenant-selection-is-shared-and-tenant-bound-rows-are-scoped-at-the-persistence-layer.md): the
  fail-closed tenant filter.
- [ADR-1093](1093-a-pairwise-subject-is-a-one-way-projection-of-the-principal-over-a-verified-sector.md): the pairwise
  projection of the `PrincipalId`.
- [ADR-1466](1466-a-client-is-its-own-principal-and-a-machine-client-acts-only-within-its-owning-node.md): a client
  acting for itself is a principal.
- [ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md): the
  connections an identity belongs to.
- Code: `DefaultPrincipalResolver`, `IFederatedIdentityLinkingPolicy`, `SubjectAuthentication`,
  `InteractiveAuthenticationEndpointHandler`, `OwnershipHandler`.
