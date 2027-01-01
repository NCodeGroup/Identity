# 1570. Claim shapers shape a stage's claims through a guarded context

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

Five mediator commands carry the claims the server issues: `GetAccessTokenSubjectClaimsCommand`,
`GetAccessTokenPayloadClaimsCommand`, `GetIdTokenSubjectClaimsCommand`, `GetIdTokenPayloadClaimsCommand` and
`GetUserInfoClaimsCommand`
([ADR-1055](1055-subject-metadata-lives-on-the-principal-and-projects-into-tokens-as-nested-claims-at-issuance.md)). A
host that wants a claim of its own registers a handler on them, as Auth0 customers write an Action. Forces:

- **The default handlers run last.** The handlers that add a token's subject claims and UserInfo's scope-gated claims
  run at `DefaultMediatorPriorities.Low`, so a host handler at the default priority sees none of the claims they add.
- **A token's claims sit in two collections.** The subject claims are filtered by `claims_supported` when
  `claims_supported_is_strict` is set; the payload claims are not.
- **Behavior is a service, a strategy collection or a mediator seam**
  ([ADR-1001](1001-behavior-is-a-service-a-strategy-collection-or-a-mediator-seam-chosen-by-one-ladder.md)): an open set
  that one caller fans out over is a strategy collection, and a host's own command handler stays possible beside it.
- **A vocabulary is open unless provably closed**, and a catalog validates a set of registrations when it is composed
  ([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)).
- **Settings merge as ceilings and floors, and an unset list restricts nothing**
  ([ADR-1010](1010-settings-merge-as-ceilings-and-floors-unset-lists-restrict-nothing-and-a-secure-baseline-supplies-defaults.md),
  [ADR-1149](1149-settings-declare-the-scopes-they-apply-to-and-the-scopes-are-a-registered-cascade.md)).
- **The BFF already shapes session claims** through `IBffSessionClaimContributor` and a guarded `BffSessionClaimContext`
  that refuses the claim types which anchor a session
  ([ADR-1290](1290-the-bff-keeps-each-session-as-an-encrypted-server-side-record-under-a-cookie-handle.md)).
- **A profile bag is writable by the end user** (ADR-1055), so its keys must never become claims a resource server
  trusts by name.
- **The family models Auth0 with more data-driven control**
  ([ADR-1025](1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).

## Decision

**A claim shaper is code a host registers by name for the stages it serves. After every default handler, the server runs
the shapers that apply to the client, in the order their relations declare, each through a context whose `Event` is
read-only and whose `Api` sets, adds and removes only the claims that bind no token. A shaper that fails refuses the
request.**

1. **The seam.** `IClaimShaper.ShapeAsync(ClaimShapingContext context, CancellationToken cancellationToken)` is a
   strategy collection in `NCode.Identity.OpenId.Authentication.Abstractions`, namespace
   `NCode.Identity.OpenId.Authentication.ClaimShaping`. `AddClaimShaper<TShaper>(name, configure)` on
   `IServiceBuilder<OpenIdAuthenticationLibrary>`, or its shorthand `AddClaimShaper<TShaper>(name, stages)` for a shaper
   without relations, registers the shaper with a `ClaimShaperRegistration` that names it, its stages, its relations and
   whether it is required
   ([ADR-1069](1069-di-registration-proves-every-prerequisite-at-compile-time-through-marker-builders.md)). The drivers,
   the catalog and the implementation of the context's `IClaimShapingApi` are in `NCode.Identity.OpenId.Authentication`,
   whose `ClaimShapingApiFactory` creates that api over a payload, so a host runs a shaper in a unit test under the
   rules the server applies
   ([ADR-1500](1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)).
   The five commands and a host's own handlers stay for what a shaper doesn't express.
2. **The stages.** `ClaimShapingStages` names `access_token`, `id_token` and `user_info`, an open vocabulary. A client
   credentials token is the `access_token` stage, with its grant type on the event and no subject.
3. **The drivers.** One handler per stage drives the shapers on the stage's last claims command:
   `GetAccessTokenPayloadClaimsCommand`, `GetIdTokenPayloadClaimsCommand` and `GetUserInfoClaimsCommand`, at
   `DefaultMediatorPriorities.Low` minus 100, after every default handler. The two payload commands carry the stage's
   subject claims as well, so a shaper sees every claim the token will carry, and the token service adds the ID token's
   subject claims that `send_id_claims_in_access_token` asks for before the access token's payload command.
4. **The event** is read-only: the stage, the tenant, the client, the grant type, the effective scopes, the requested
   resources, the request's `claims` parameter, and, for a token bound to an end user, the subject with its `acr`,
   `amr`, `auth_time` and identity provider. `GetMetadataAsync` reads the principal's metadata bags through
   `IPrincipalMetadataProvider` only when a shaper asks.
5. **The api changes claims and nothing else.** It reads the claims, sets a claim type to one or more values, adds a
   claim, removes a claim type and flattens a bag (item 8). It neither denies issuance nor changes scopes or audiences:
   a refusal stays with the `Validate…` commands and the audience with resource-server resolution, so a shaper can't
   widen what a token may do.
6. **Reserved claim types.** `ClaimShapingReservedClaimTypes` holds `iss`, `sub`, `aud`, `exp`, `nbf`, `iat`, `jti`,
   `client_id`, `cnf`, `sid`, `scope`, `tid`, `auth_time`, `acr`, `amr`, `nonce`, `azp`, `at_hash`, `c_hash`, `s_hash`,
   `act`, `idp`, `urn:ncode:identity:connection` and `urn:ncode:identity:presented`, the claims that bind a token to its
   issuer, subject, client, lifetime, confirmation, session, authentication, connection and actor. The api refuses to
   set, add or remove one with `ArgumentException`. The set is closed: only the server states each of them.
   - `act` names the actor of a delegation
     ([ADR-1101](1101-token-exchange-issues-delegation-and-impersonation-tokens-from-tokens-the-tenant-issued.md)). A
     token exchange writes it into the payload before the shapers run. Without it a delegation token reads as an
     impersonation token, and one a shaper made up would name an actor that presented no token.
   - `idp` and `urn:ncode:identity:connection` name the connection the subject signed in through
     ([ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md)), a fact
     of the authentication as `acr`, `amr` and `auth_time` are.
   - `urn:ncode:identity:presented` marks a token's descent from a token an upstream provider issued, which bounds the
     lifetime of every token exchanged for it
     ([ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md)).
   - `may_act` stays open. The server writes none and reads it from a subject token as the permission for an actor, so a
     host that allows a delegation states it itself.
   - `email_verified`, `phone_number_verified` and the metadata bags stay open too. They are facts about the user that
     bind no token, and a host that writes its own `email` says whether it is verified.
7. **Where a shaped claim lands.** Any other name may be set, so a shaper can write a standard claim such as `email`. A
   claim the api sets or adds lands in the payload dictionary, which the api hides, so `claims_supported` doesn't filter
   it: it describes what a client may request, and a host's own code is deliberate. A removal removes the type from both
   collections.
8. **Namespaced flattening.** `FlattenNamespaced(string @namespace, JsonElement bag)` writes each key of an object as
   the claim `namespace + key`.
   - The namespace is an absolute `https` URI without a query or fragment, ending in `/`, of at most 128 characters, so
     a flattened key is collision-resistant (RFC 7519 §4.2) and never a top-level claim; another namespace throws
     `ArgumentException`.
   - A key has 1 to 64 characters from `A`–`Z`, `a`–`z`, `0`–`9`, `_`, `.` and `-`.
   - A string becomes a string claim, an integral number an `Integer64` claim, another number a `Double` claim, `true`
     and `false` a `Boolean` claim, and an array or an object a JSON claim; `null` writes nothing.
   - A bag that isn't an object, holds more than 32 keys, holds a key outside the rule, or whose JSON text is longer
     than 4,096 UTF-8 bytes is refused whole: the method returns `false` and adds nothing.
   - Whole-bag nesting under `profile_metadata` and `system_metadata` stays the default projection.
9. **Ordering.** A registration names the shapers it runs `Before` and `After`. `DefaultClaimShaperCatalog` validates
   the set when the host starts: a duplicate name, a relation to a shaper that isn't registered, and a cycle each fail
   with `InvalidOperationException` naming the shapers. It derives one order per stage from the relations, breaking ties
   by registration order, so the same registrations give the same order on every run. A tenant chooses which shapers
   apply, never their order.
10. **Failure and cost.** A shaper that throws, or that hasn't finished within 5 seconds, fails the request closed:
    `ClaimShaperFailed` is logged with the shaper, the stage and the client, never a claim value, and the request is
    answered `server_error` with `500`, so no token is issued and no UserInfo claim is disclosed or audited. The bound
    is fixed, not a setting. Each run is measured by the histogram `ncode.identity.claim_shaping.duration`, in seconds,
    tagged with the shaper's name, the stage and the outcome `applied` or `failed`; the names are bounded because a host
    registers its shapers
    ([ADR-1197](1197-telemetry-has-one-owner-per-signal-bounded-attributes-and-spans-that-mirror-their-histograms.md)).
11. **Who controls a shaper.** A host registers code; the setting `claim_shapers`, a list of names that applies to
    tenants and clients and merges by `Intersect`, chooses which registered shapers apply. An unset selection applies
    every registered shaper, a narrower scope never adds back a shaper a broader one left out, and a registration marked
    required always applies. The setting's rule refuses a name that no shaper registers at every entry point, and
    `ClaimShaperSelectionCoherenceRule` refuses one wherever a client's settings are written or bounded
    ([ADR-1206](1206-a-clients-settings-are-checked-by-registered-coherence-rules-wherever-they-are-written-or-bounded.md)).
12. **Who sees them.** The management capabilities document lists each registered shaper with its stages, its place in
    each stage's order and whether it is required
    ([ADR-1067](1067-the-management-api-publishes-one-composable-capabilities-document-that-only-an-authenticated-management-caller-reads.md)),
    and `GET /api/tenants/{tenantId}/clients/{clientId}/claim-shapers` answers the shapers that apply to a client, by
    stage, in order. Both need the authority other management reads need
    ([ADR-1424](1424-a-management-route-authorizes-at-the-node-it-names-before-it-reads-through-replaceable-validators.md)).

## Options considered

- **Raw command handlers and helpers only.** Rejected: a handler at the default priority runs before the defaults, and
  nothing guards the reserved claim types.
- **New typed commands in place of the five.** Rejected: every default handler and host handler would move for no gain
  in what a host can express.
- **A shaper that may deny issuance or change scopes and audiences, as Auth0's `api.access.deny` does.** Rejected: it
  would widen or narrow what a token may do outside the validation and resource-server rules.
- **Collision-resistant names for every shaped claim.** Rejected: it would forbid the standard claims a host wants to
  add, such as `email`.
- **Shaped claims subject to `claims_supported`.** Rejected: a host's registered code would be silently filtered.
- **The mediator's integer priority, registration order alone, or a per-tenant order.** Rejected: priorities collide
  across packages, registration order hides dependencies, and an order as tenant data can break a host's own invariant.
- **Skipping a shaper that fails.** Rejected: a claim a resource server relies on to refuse access would be missing from
  a valid token.
- **Declarative rules a tenant stores, or code a tenant uploads.** Rejected: running a tenant's code in a cell shared
  with other tenants is a security boundary no story here takes on.
- **A strategy collection driven after the defaults, with relations, a selection setting and a guarded context.**
  Chosen.

## Consequences

- A host writes one class and one registration to add, replace or remove a claim in a token or a UserInfo response.
- A shaped claim is never filtered by `claims_supported`, so a host lists it there itself when clients should discover
  it.
- A shaper that throws takes token issuance down for the clients it applies to, which its metrics and logs show.
- A shaper's cost is paid on every issuance it applies to; a shaper that reads metadata pays one indexed read.

## References

- [ADR-1055](1055-subject-metadata-lives-on-the-principal-and-projects-into-tokens-as-nested-claims-at-issuance.md):
  Subject metadata lives on the principal and projects into tokens as nested claims at issuance
- [RFC 7519 §4.2](https://www.rfc-editor.org/rfc/rfc7519#section-4.2), public claim names
- Issue [#1404](https://github.com/NCodeGroup/Identity/issues/1404)
