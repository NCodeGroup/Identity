# 1556. A tenant key rotates on demand, and any generated key can opt in to roll over

- **Status:** Accepted
- **Date:** 2026-12-28
- **Deciders:** NCode Group

## Context

The keys the server provisions for a tenant roll over on their own
([ADR-1404](1404-a-tenants-provisioned-keys-roll-over-ahead-of-retirement-and-expire-after-a-grace.md)): a successor is
published for the activation delay before it signs, and a retired key stays published for a grace that covers every
token it protected. Two kinds of key sit outside that loop. The forces:

- **A compromise needs a hand-over the operator chooses.** Deleting a key retires it at once, and its replacement waits
  for the next seed or pass, so a tenant can be without a signing key until then. An operator answering a compromise
  wants the successor to sign now; an operator retiring a key on a schedule of their own wants it published for the
  delay first.
- **An operator's key and a resource server's key keep the instants their creator gave them.** The windows are honored
  ([ADR-1403](1403-a-stored-secret-has-an-active-window-inside-its-validity-window-honored-on-every-use.md)), but no
  successor is generated, so the key stops signing at its retirement and nothing takes over.
- **The provisioned keys' manager makes choices an operator's key must not take.** The rollover retires a provisioned
  key whose algorithm the tenant's settings stop using, and replaces one whose custody the settings change. An operator
  chose their key's algorithm and custody, so a key of theirs that rolls over keeps both.
- **A successor's material is revealed nowhere.** The management API shows a generated key's material once, in the
  response that creates it ([ADR-1050](1050-a-secret-is-generated-by-the-server-revealed-once-and-never-cached.md)). A
  successor the server generates on its own is never shown, so only a key whose private half the server alone uses can
  roll over without a party losing it.

## Decision

**A tenant's key rotates on demand to a successor like itself, with the hand-over and the successor's retirement the
operator chooses. A tenant's key or a resource server's key that the server generates can opt in to roll over as itself,
and the background pass then generates its successors as it does a provisioned key's.**

1. **The rotation route.** `POST /api/tenants/{tenantId}/secrets/{secretId}/rotate` takes a `RotateTenantKeyRequest` and
   answers `201` with the successor's `SecretResource`.
   - `activatesWhen` is the hand-over, when the successor starts to sign or encrypt and the rotated key stops: the
     request's instant, never earlier than now less the tenant's clock skew, an instant within it taken as now, or now
     plus the tenant's `tenant_key_activation_delay` when it is omitted.
   - `handOverNow` hands over at the server's own instant, which no client clock can make late, and excludes
     `activatesWhen`; it answers a compromise.
   - `retiresWhen` is the successor's retirement: later than `activatesWhen`, or `activatesWhen` plus the tenant's
     `tenant_key_lifetime` when it is omitted. The successor expires at its retirement plus the retirement grace.
   - `automaticRollover` picks the successor's manager: omitted keeps the rotated key's, `true` opts the successor in to
     roll over as itself, and `false` leaves it the operator's to keep.
2. **The successor is a key like the rotated one.** It has the rotated key's type, size, curve, algorithm and use, and
   its custody: a key the server holds stays there, and a key a key management service holds gets a successor created in
   the same provider. It is generated through the rollover's own generator and published from now.
3. **One key keeps signing.** The rotated key retires at the hand-over, unless it retires sooner on its own, and expires
   at the hand-over plus the grace, never later than its own expiry. Its pending successors, the published keys like it
   that would activate after now, retire at once, so the rotation's successor is the only key of its kind that takes
   over.
4. **Only a key the server can replace rotates.** The key is an asymmetric key the server generated, bound to an
   algorithm and a use and not yet retired; an imported key, a bound key management service key, a shared secret and a
   key bound to no algorithm answer `400`, because the server cannot generate their holder's successor. The route needs
   `Create` and `Update` authority at the tenant, honors `If-Match`, answers `409` while a move fences the tenant's keys
   and `412` when another change to the tenant's keys wins the race, a lost race the shared filter answers. A status the
   route does not know, from a replacement of `ITenantKeyRotator`, answers `500`: the route fails closed, because it
   cannot tell what the rotation changed. The rotation is recorded as the successor's creation and an update of the
   rotated key, when the rotation changes it, and of each pending key it retired. To retire a compromised key's tokens
   at once, an operator rotates it with `handOverNow` and then deletes it.
5. **A generated key opts in to roll over as itself.** `automaticRollover: true` on `CreateSecretRequest`, for a
   tenant's or a resource server's key, and on `CreateRemoteSecretRequest`, for a tenant's key in a key management
   service, stores the key with `managedBy` `key_rollover` (`SecretManagers.KeyRollover`). Only an asymmetric key bound
   to an algorithm and a use opts in. Every owner's create route takes the one `CreateSecretRequest`, as the console
   addresses every owner's secrets through one contract
   ([ADR-1257](1257-the-management-console-addresses-every-owners-secrets-settings-and-roles-through-one-owner-value.md));
   a client's route refuses `automaticRollover` with `400`, since the client holds its material, and so does a
   connection's, since the provider has to know a new public key first. This keeps
   [ADR-1476](1476-the-management-api-creates-a-tenants-remote-key-and-binds-one-only-after-proving-it.md) decision 2,
   which keeps the remote-key fields off the shared contracts: `automaticRollover` is not one of them, since the
   remote-key fields need a route of their own, with its authorization and key management service calls, while
   `automaticRollover` is one flag that two of the four owners honor on the route each already takes.
6. **A key that rolls over as itself.** The planner of
   [ADR-1404](1404-a-tenants-provisioned-keys-roll-over-ahead-of-retirement-and-expire-after-a-grace.md) treats the keys
   like one another, of one type, size, curve, algorithm, use and custody, as one chain: while the chain's last key
   retires within the activation delay plus the pass interval, a successor like it is generated, published now and
   activating at that retirement. Its expiry moves with a raised grace, and it is removed once it has expired. It is
   never retired for an algorithm the tenant's settings stop using or for a custody change, because the operator chose
   both. A chain whose keys satisfy a provisioned key the tenant uses is carried on by the provisioned keys, so one
   chain serves an algorithm. The chain ends when its last key retires without a successor, as after a rotation with
   `automaticRollover` `false`.
7. **A resource server's keys roll over in the tenant's pass.** The background pass runs whether or not key provisioning
   is enabled; with it disabled, it changes only the opted-in keys. After each tenant's own keys, it changes the
   opted-in keys of each of the tenant's resource servers, each in its own unit of work under the tenant's settings and
   the tenant's key custody fence. Every change is a `tenant.key.*` audit event whose resources are the resource
   server's secret, the resource server and the tenant.
8. **A resource server's successor is the server's alone.** Opt in a resource server's key only when the server alone
   uses its private half, such as a key the server decrypts the resource server's tokens with at introspection. A
   resource server that decrypts its own tokens holds its key's material, so its keys stay the operator's.

## Options considered

- **Delete the key and wait for the pass.** Rejected: the hand-over is whenever the next seed or pass runs, and a tenant
  whose rollover is off gets no successor at all.
- **Give an opted-in key the provisioned keys' manager, `tenant_key_rollover`.** Rejected: that manager retires a key
  whose algorithm the tenant's settings stop using and replaces one in another custody, choices an operator's key keeps.
- **Opt a live key in through an update.** Rejected: a rotation already hands a key over to a successor with the manager
  the operator picks, and changing the manager of a key mid-life lets its chain start or end without a hand-over.
- **Reveal a resource server's successor to the resource server.** Rejected: a generated key's material is revealed
  once, in the response that creates it, and a background pass answers no one.
- **A create request of its own for the owners that opt in.** Rejected: it splits the one create contract every owner's
  route takes, and the client route's refusal states the one owner that cannot honor the field.
- **Chosen: the decision above.** Rotation and opt-in reuse the rollover's planner, generator and audit trail, and one
  key of a kind signs at every instant.

## Consequences

- An operator answers a compromise with one rotation and one delete, and a tenant never waits on a pass for its
  replacement key.
- A tenant whose deployment brings its own keys can still have them roll over, key by key.
- A resource server's key that rolls over is useful only to the server, so the opt-in is the operator's choice per key.
- The console's Secrets tab rotates a tenant's key and offers the opt-in for an asymmetric key on its create form.

## References

- [ADR-1404](1404-a-tenants-provisioned-keys-roll-over-ahead-of-retirement-and-expire-after-a-grace.md): A tenant's
  provisioned keys roll over ahead of retirement and expire after a grace — the planner and the pass
- [ADR-1403](1403-a-stored-secret-has-an-active-window-inside-its-validity-window-honored-on-every-use.md): A stored
  secret has an active window inside its validity window, honored on every use — the instants
- [ADR-1050](1050-a-secret-is-generated-by-the-server-revealed-once-and-never-cached.md): A secret is generated by the
  server, revealed once and never cached — why a successor's material is never shown
- `DefaultTenantKeyRotator` — the rotation, and `DefaultTenantKeyRolloverPlanner` — the chains
