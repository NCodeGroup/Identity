# Key Rollover

> **Every tenant's signing and encryption keys roll over on a schedule, without an outage and without an operator.**
> Each successor is published before the first token it signs, and each retired key stays published until every token it
> protected has expired.

|                    |                                                                                                                                                                                                                                                                                    |
| ------------------ | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Status**         | Available: the keys the server provisions for every tenant                                                                                                                                                                                                                         |
| **Packages**       | `NCode.Identity.OpenId.Core` (the planner, the rollover and the background pass), `NCode.Identity.Secrets.Persistence.Abstractions` (the lifecycle on the stored secret), `NCode.Jose` and `NCode.Jwt` (selection and validation), `NCode.Identity.OpenId.Authentication` (the key set) |
| **Key decisions**  | [ADR-1403](../decisions/1403-a-stored-secret-has-an-active-window-inside-its-validity-window-honored-on-every-use.md), [ADR-1404](../decisions/1404-a-tenants-provisioned-keys-roll-over-ahead-of-retirement-and-expire-after-a-grace.md), [ADR-1169](../decisions/1169-every-tenant-is-provisioned-with-a-persisted-key-for-each-configured-algorithm-it-uses.md) |
| **Operator guide** | The tenant settings `tenant_key_lifetime`, `tenant_key_activation_delay` and `tenant_key_retirement_grace`; the configuration section `OpenId:Tenant:KeyRollover`                                                                                                                |

## The promises

|     | Promise                                                                                                                                                                                      |
| --- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 1   | A provisioned key signs or encrypts for a bounded time, 90 days by default, and is then replaced.                                                                                            |
| 2   | A successor is published in the tenant's JSON Web Key Set before it signs, two days by default, so a verifier that caches the set already holds it.                                           |
| 3   | A retired key stays published, and verifies, for a grace that is never shorter than the longest token lifetime plus the clock skew, read at every pass, so no token outlives the key that verifies it. |
| 4   | Exactly one key per algorithm signs at any instant, and the hand-over is the clock passing an instant on every replica, with no coordination and no gap.                                     |
| 5   | A tenant is never left without a key that signs: the seed that runs whenever the tenant is served, and the background pass, both repair it.                                                  |
| 6   | A key the rollover provisioned (`managedBy` is `tenant_key_rollover`) retires when the tenant stops using its algorithm and leaves the store once it has expired. A key an operator generated or imported through the management API keeps the lifecycle its creator gave it, unless the operator opted it in to roll over as itself (`managedBy` is `key_rollover`). |
| 7   | Every change the server makes to a key is an audit event with the `system` actor, published once the change is committed, and never carries key material.                                   |
| 8   | The management API and console show where every key stands: when it activates, retires and expires, its state, and whether the server manages it.                                            |
| 9   | An operator rotates a tenant's key on demand, choosing the hand-over and the successor's retirement, and a generated tenant or resource server key rolls over as itself once its creator opts it in. |

## Why this matters

A signing key that never changes is a key whose compromise is never bounded: every token a thief mints with it is
accepted until someone notices. The current guidance (NIST SP 800-57, FAPI, OpenID Connect Core §10.1.1) bounds a key's
cryptoperiod and rotates on a schedule, but a rotation done wrong is an outage: a verifier that cached the key set
before the new key appeared refuses every token the new key signs, and a key removed too soon refuses tokens that are
still valid. Rollover is only safe when publication leads use and retirement leads removal by enough, on every replica,
every time.

## How it works, in one picture

```mermaid
timeline
    title One provisioned key, from creation to removal
    Created : Generated and published in the JWKS : Verifies and decrypts
    Activates (+ delay) : Signs and encrypts : Its predecessor retires at this instant
    Retires (+ lifetime) : Stops signing : Its successor, generated ahead, activates
    Expires (+ grace) : Leaves the JWKS and the store : No token it protected is still valid
```

1. When a tenant is seeded it gets one key per algorithm it uses, active at once.
2. While the last key that signs retires within the activation delay plus the pass interval, its successor is generated,
   published now and activating at the hand-over; one plan chains successors until the keys sign past that horizon.
3. At the hand-over the credential selector on every replica picks the successor, because the predecessor has retired
   and the successor is active; the key set still publishes both.
4. After the grace the predecessor expires: it is neither published nor tried, and the next pass removes it. A grace
   raised in the meantime, by a setting or a longer token lifetime, moves the expiry later first.
5. Every step is recorded in the audit trail once it is committed.

## Why this design

| Approach                                     | Publication leads use | Retirement leads removal | Replicas agree              | Idle tenants roll over |
| -------------------------------------------- | --------------------- | ------------------------ | --------------------------- | ---------------------- |
| **Lifecycle instants on the key (chosen)**   | Yes, by the delay     | Yes, by the grace        | Yes, by the clock           | Yes, by the pass       |
| A state column a job advances                | Only as fast as the job | Only as fast as the job | Only after the job's write  | Yes                    |
| Rotate on access only                        | Yes                   | Yes                      | Yes                         | No                     |
| Operator-driven rotation only                | Depends on the operator | Depends on the operator | Yes                         | No                     |

<details>
<summary>Options we rejected</summary>

- Rotating on the job dispatcher, rotating only on access, rotating only in the background, an overlap of two active
  keys, keeping expired keys, a fixed grace, and an `activated` event at every hand-over:
  [ADR-1404, Options considered](../decisions/1404-a-tenants-provisioned-keys-roll-over-ahead-of-retirement-and-expire-after-a-grace.md#options-considered).
- Two instants with the overlap expressed by two keys, a state column, nullable inner instants, expiry judged without
  tolerance, and filtering expired keys out of the collection:
  [ADR-1403, Options considered](../decisions/1403-a-stored-secret-has-an-active-window-inside-its-validity-window-honored-on-every-use.md#options-considered).

</details>

## The lifecycle of a stored secret

Every stored secret, a tenant's key, a client's key or shared secret, or a resource server's key, carries four instants:
`CreatedWhen`, `ActivatesWhen`, `RetiresWhen` and `ExpiresWhen`, in that order. The active window, from activation to
retirement, is when the key signs or encrypts; the validity window, from creation to expiry, is when it verifies,
decrypts and is published. A secret with no lifecycle of its own, such as a client's shared secret, is active for its
whole validity. The windows are judged at each use: the credential selector picks only an active key, the JSON Web Token
validator tries only an unexpired key (with the clock skew as tolerance), and the JSON Web Key Set publishes only an
unexpired key.

> [!TIP]
> [ADR-1403](../decisions/1403-a-stored-secret-has-an-active-window-inside-its-validity-window-honored-on-every-use.md),
> `PersistedSecret`, `SecretLifecycle`, `KeyMetadataExtensions`, `DefaultCredentialSelector`, `DefaultJwtValidator`,
> `DefaultJwksEndpointHandler`.

## The settings

| Setting                        | Default | Merge         | Meaning                                                                                                                                   |
| ------------------------------ | ------- | ------------- | ----------------------------------------------------------------------------------------------------------------------------------------- |
| `tenant_key_lifetime`          | 90 days | `Min` (ceiling) | How long a provisioned key signs or encrypts.                                                                                           |
| `tenant_key_activation_delay`  | 2 days  | `Max` (floor) | How long a successor is published before it activates.                                                                                    |
| `tenant_key_retirement_grace`  | 7 days  | `Max` (floor) | How long a retired key stays published. Raised to the longest lifetime of the tokens the tenant protects with its keys plus `clock_skew`. |
| `tenant_key_provider`          | empty   | `Replace`     | The key management service that holds the tenant's provisioned keys, signature and encryption alike: `aws-kms`, `azure-key-vault` or `google-cloud-kms`. Empty keeps them local. |

`OpenId:Tenant:KeyRollover:TokenLifetimeSettings` names the settings whose lifetimes the grace covers: the ID token,
access token, JWT-secured authorization response and request object lifetimes when configuration names none, and exactly
the names configuration lists otherwise, so a deployment can drop or replace a default; the host refuses to start when
an entry names no registered setting a tenant's effective settings read as a duration.
`OpenId:Tenant:KeyRollover:Interval` (one hour) is how often the background pass runs. A key lifetime longer than the
activation delay plus the interval keeps one upcoming key per algorithm; a shorter one keeps as many upcoming keys as
fit in the delay plus the interval, each generated under the tenant's master key, so the successor is always published
for the whole delay. The provisioned keys roll over only while key provisioning (`OpenId:Tenant:KeyProvisioning`) is
enabled; a deployment that brings its own keys manages their lifecycle through the management API, which accepts
`activatesWhen` and `retiresWhen` on every create, import and update, keeps the stored instants when an update omits
them, rotates a key on demand and opts a generated key in to roll over as itself
([Rotation on demand and opt-in rollover](#rotation-on-demand-and-opt-in-rollover)).

A key's custody is part of what the tenant provisions. When `tenant_key_provider` names a service, every key the
rollover provisions, signature and encryption alike, is held there, and a key held in another custody is superseded: its
successor is generated in the selected custody and published for the activation delay, activates at the hand-over, and
the superseded key retires at that instant with the reason `custody_changed` and expires after the grace, as any retired
key does. A key an operator generated or imported keeps its own lifecycle. See [Remote Keys](./remote-keys.md).

> [!TIP]
> [ADR-1404](../decisions/1404-a-tenants-provisioned-keys-roll-over-ahead-of-retirement-and-expire-after-a-grace.md),
> `DefaultSettingDescriptorDataSource`, `OpenIdTenantKeyRolloverOptions`, `TenantKeyLifetimes`.

## The planner and the two paths

One planner, `DefaultTenantKeyRolloverPlanner`, decides from the keys a tenant holds and its effective settings what
changes at an instant: the keys to generate, the published keys to activate at once, the keys to retire, the keys whose
expiry moves to the end of a raised grace, and the expired keys to remove. It touches only the keys the rollover
provisioned, which carry `managedBy: tenant_key_rollover`. The seed contributor applies the plan whenever the tenant is
materialized, in the seed's unit of work, and `TenantKeyRolloverService` applies it in the background: one replica per
interval, the one that claims the interval's window through NCode.Coordination, walks each enabled team in turn, judging
that team's seeded tenants, and only those, against that team's effective settings. A disabled team is skipped, and a
team the pass cannot handle is logged before the next one runs. Each tenant is changed in its own unit of work under the
tenant's optimistic concurrency, so an overlapping seed or pass loses the race for that tenant and leaves it to the
winner. The audit events of a change are published once its unit of work has committed, so a lost race records nothing;
they are the one record of the change, and the publishing and the announcement that follow a commit run on their own
bounded token, so a stopping host or a failed publish leaves the committed change in place. A tenant the pass changed is
announced, so every replica evicts it and serves its keys as they are.

A cell changes only the keys of a tenant it holds. Before the seed or the pass applies a plan that changes keys,
`ITenantKeyCustodyGuard` reads the tenant's key-custody fence from the cell's own database. A tenant whose keys are
leaving or arriving in a move, or one the cell does not hold, keeps its keys, so a cell never destroys a remote key the
other cell uses, and the guard never reads the global directory. A plan that changes nothing reads no fence.

> [!TIP]
> [ADR-1404](../decisions/1404-a-tenants-provisioned-keys-roll-over-ahead-of-retirement-and-expire-after-a-grace.md),
> [ADR-1412](../decisions/1412-a-settings-change-reaches-every-replica-at-once-and-is-reconciled-per-team-against-what-changed.md),
> `DefaultTenantKeyRolloverPlanner`, `DefaultTenantKeyRollover`, `TenantKeyRolloverService`, `TenantKeySeedHandler`.

## Rotation on demand and opt-in rollover

An operator hands a tenant's key over to a successor whenever they choose, and a key the server generates for a tenant
or a resource server can roll over on its own, as a provisioned key does.

- **Rotating a key.** `POST /api/tenants/{tenantId}/secrets/{secretId}/rotate` takes a `RotateTenantKeyRequest` and
  answers `201` with the successor's `SecretResource`. `activatesWhen` is the hand-over, now or later, and defaults to
  now plus `tenant_key_activation_delay`. `handOverNow: true` hands over at the server's own instant, and an
  `activatesWhen` within the tenant's clock skew before the server's instant is taken as now. `retiresWhen` is the
  successor's retirement, after the hand-over, and defaults to the hand-over plus `tenant_key_lifetime`;
  `automaticRollover` picks the successor's manager: omitted keeps the rotated key's, `true` opts the successor in and
  `false` leaves it the operator's. The successor has the rotated key's type, size, curve, algorithm, use and custody,
  and expires at its retirement plus the grace. The rotated key retires at the hand-over and expires at the hand-over
  plus the grace, never later than its own expiry, and the published keys like it that would activate later retire at
  once, so one key of its kind signs. Only an asymmetric key the server generated, bound to an algorithm and a use and
  not yet retired, rotates; any other answers `400`. The route needs `Create` and `Update` authority at the tenant,
  honors `If-Match`, answers `409` while a move fences the tenant's keys and `412` when another change wins the race.
  The rotation is recorded as the successor's `tenant.secret` creation and an update of the rotated key, when the
  rotation changes it, and of each pending key it retired, with the `administrator` actor. The console's Secrets tab
  rotates a tenant's key, at once to answer a compromise, and its create form offers the opt-in for an asymmetric key.
- **Answering a compromise.** Rotate the key with `handOverNow: true`, so its successor signs at once, then delete it,
  so it neither verifies nor decrypts.
- **Opting a key in.** `automaticRollover: true` on `CreateSecretRequest`, for a tenant's or a resource server's key, or
  on `CreateRemoteSecretRequest`, for a tenant's key in a key management service, stores the key with `managedBy`
  `key_rollover`. Only an asymmetric key bound to an algorithm and a use opts in, and a client's secret never does. A
  rotation's `automaticRollover` sets only its successor's manager: `true` opts the successor in and `false` leaves it
  the operator's, while the rotated key keeps its own and retires at the hand-over.
- **A key that rolls over as itself.** The planner keeps a chain of keys like one another: while its last key retires
  within the activation delay plus the pass interval, a successor like it is generated, published now and activating at
  that retirement; its expiry moves with a raised grace, and it leaves the store once it has expired. It is never
  retired for an algorithm the tenant's settings stop using or for a custody change. A chain whose keys satisfy a
  provisioned key the tenant uses is carried on by the provisioned keys, so one chain serves an algorithm.
- **A resource server's keys.** The background pass runs whether or not key provisioning is enabled, changing only the
  opted-in keys while it is disabled, and after each tenant's own keys it rolls over the opted-in keys of each of the
  tenant's resource servers, each in its own unit of work, under the tenant's settings and key custody fence. A
  successor's material is never shown, so opt in a resource server's key only when the server alone uses its private
  half, such as a key the server decrypts the resource server's tokens with at introspection.

> [!TIP]
> [ADR-1556](../decisions/1556-a-tenant-key-rotates-on-demand-and-any-generated-key-can-opt-in-to-roll-over.md),
> `ITenantKeyRotator`, `DefaultTenantKeyRotator`, `RotateTenantKeyRequest`, `SecretManagers`.

## The audit trail

Every change is a `tenant.key.generated`, `tenant.key.activated`, `tenant.key.retired`, `tenant.key.extended` or
`tenant.key.removed` event in the `key` category with the `system` actor, the key's secret and its tenant as resources,
and the reason, key identifier, type, algorithm, use and the three instants as details, published once the change is
committed. A resource server's key names the resource server's secret, the resource server and the tenant as resources.
See [audit records](../audit-records.md).

## Limits and roadmap

- **A resource server's successor is the server's alone.** A resource server that decrypts its own tokens holds its
  key's material, and the server never shows a successor's, so its keys stay the operator's to replace.
- **A short lifetime means many published keys.** A tenant whose key lifetime is shorter than its activation delay plus
  the pass interval holds several upcoming keys per algorithm at once, so a verifier always has the successor for the
  whole delay; the settings permit it, and nothing bounds the count but the three durations.

## Further reading

- Decisions:
  [ADR-1556](../decisions/1556-a-tenant-key-rotates-on-demand-and-any-generated-key-can-opt-in-to-roll-over.md),
  [ADR-1403](../decisions/1403-a-stored-secret-has-an-active-window-inside-its-validity-window-honored-on-every-use.md),
  [ADR-1404](../decisions/1404-a-tenants-provisioned-keys-roll-over-ahead-of-retirement-and-expire-after-a-grace.md),
  [ADR-1412](../decisions/1412-a-settings-change-reaches-every-replica-at-once-and-is-reconciled-per-team-against-what-changed.md),
  [ADR-1169](../decisions/1169-every-tenant-is-provisioned-with-a-persisted-key-for-each-configured-algorithm-it-uses.md),
  [ADR-1471](../decisions/1471-a-tenants-signing-and-encryption-keys-can-be-held-in-a-key-management-service.md),
  [ADR-1320](../decisions/1320-a-rotated-client-secret-overlaps-its-replacement-until-it-expires-or-is-deleted.md)
- Code: [`Tenants/Keys`](../../src/NCode.Identity.OpenId.Core/Tenants/Keys),
  [`SecretLifecycle`](../../src/NCode.Identity.Secrets.Persistence.Abstractions/SecretLifecycle.cs),
  [`DefaultCredentialSelector`](https://github.com/NCodeGroup/Jose/blob/v0.5.1/src/NCode.Jose/Credentials/DefaultCredentialSelector.cs),
  [`DefaultJwtValidator`](https://github.com/NCodeGroup/Jose/blob/v0.5.1/src/NCode.Jwt/Validation/DefaultJwtValidator.cs),
  [`DefaultJwksEndpointHandler`](../../src/NCode.Identity.OpenId.Authentication/Endpoints/Jwks/DefaultJwksEndpointHandler.cs)
