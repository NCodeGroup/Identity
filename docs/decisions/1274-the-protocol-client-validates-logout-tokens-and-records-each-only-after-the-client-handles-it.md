# 1274. The protocol client validates logout tokens and records each only after the client handles it

- **Status:** Accepted
- **Date:** 2026-10-28
- **Deciders:** NCode Group

## Context

The backend-for-frontend ([design](../backend-for-frontend.md) §5.8, issue #123) ends a user's sessions when the OP
sends a back-channel logout request, and it must not act on a `logout_token` before the token is validated. The design
puts logout-token validation, and the `jti` check against a coordination record, in the protocol client, and
[ADR-1280](1280-the-protocol-client-validates-and-decrypts-every-provider-issued-jwt-through-one-core-under-registered-algorithms.md)
sets the signature policy for every provider-issued JWT, and
[ADR-1273](1273-the-protocol-client-validates-id-tokens-and-their-token-hashes-under-openid-connect-core.md) the
per-client `IdTokenSigningAlgorithms` that limits an ID token's algorithms. `NCode.Identity.OpenId.Client` validates a
logout token under OpenID Connect Back-Channel Logout 1.0 §2.6.

A logout token has different required claims from an ID token (`events`, `jti`, `sid` or `sub`, and no `nonce`) and a
different `typ`. The OP signs it with the client's `id_token_signed_response_alg`, so the ID-token signature policy
applies to it.

A handled token must be refused when it is replayed (§2.6 step 8), so its `jti` has to be recorded. The OP's
`BackChannelLogoutDeliveryJobHandler` retries every non-success answer with the same `logout_token`, and §2.8 has the
relying party answer `400 Bad Request` when logout fails, which asks the OP to retry. A `jti` recorded during validation
would make that retry look like a replay and the sessions would never be ended (issue #349). The `jti` is therefore
recorded only once the client has acted on the token.

## Decision

**The protocol client validates a logout token as a signed JWT under the ID-token signature policy, checks the
Back-Channel Logout claims, refuses a `jti` it has recorded as handled, and records the `jti` only when the caller
reports that it handled the token. An invalid token is returned as data.**

1. **A separate validator.** `ILogoutTokenValidator` is a contract of its own, not a mode of `IIdTokenValidator`, so
   each contract keeps its claim rules exact. It validates under Back-Channel Logout 1.0 §2.6 through the shared
   provider-JWT core of
   [ADR-1280](1280-the-protocol-client-validates-and-decrypts-every-provider-issued-jwt-through-one-core-under-registered-algorithms.md),
   with the ID-token signature policy.
2. **Token checks.** The JWT validation adds NCode.Jose's logout token profile, `ValidateLogoutToken`
   (`NCode.Jwt.Profiles`), which checks `iss`, `aud`, which holds the client id and no other audience, and `exp` and
   `iat` (both required), with a 5-minute clock skew; the client adds a 10-minute `MaxLifetime` measured from the
   earlier of `iat` and `nbf`. The specification prefers at most two minutes and the NCode OP issues two; 10 minutes
   tolerates OPs that issue longer-lived tokens while it bounds the replay window and the number of entries the replay
   store holds.
3. **Claim checks.** The profile checks the claims with the signature:
   - `typ`, when present, is `logout+jwt`. The profile accepts an untyped token, because §2.4 only recommends the type,
     and so a token typed `JWT` too; the client adds a `TokenTypeRequirement` that refuses an ID token's `JWT`
     ([NCodeGroup/Jose ADR-1645](https://github.com/NCodeGroup/Jose/blob/v1.0.0/docs/decisions/1645-each-token-profile-checks-typ-through-tokentyperequirement-and-accepts-an-untyped-token-only-where-its-specification-permits-one.md)).
   - `sub` and `sid`, when present, are non-empty strings, otherwise the failure code is `invalid_claim`, and at least
     one of them is present, otherwise `missing_required_claim`.
   - `events` holds the `http://schemas.openid.net/event/backchannel-logout` event, and each of its events is an object,
     otherwise `invalid_events`.
   - `nonce` is absent, otherwise `prohibited_claim`.
   - `jti` is a non-empty string, otherwise `missing_required_claim`.

   The client's own checks follow: `sid` is present when `ClientRegistration.BackchannelLogoutSessionRequired` is set,
   otherwise `missing_required_claim`, and the replay lookup of point 5 comes last.
4. **`BackchannelLogoutSessionRequired` on `ClientRegistration`.** The property (default `false`) mirrors the registered
   `backchannel_logout_session_required`, as `IdTokenSigningAlgorithms` mirrors `id_token_signed_response_alg`. It is
   per client, not process configuration, because two clients of one process can register differently. The BFF sets it
   from its frontend option, which defaults to `true`.
5. **The replay key.** `CoordinationKeys.Create` builds it in the host's keyspace and its `client` segment from the
   purpose `logout_token_jti` and the base64url SHA-256 of the length-prefixed UTF-8 issuer, client identifier and
   `jti`, and it names an empty NCode.Coordination record
   ([ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)).
   A `jti` is therefore scoped to its issuer and client, distinct component lists never collide, and request text never
   reaches the store. The client package references only `NCode.Identity.Coordination.Abstractions`,
   `NCode.Coordination.Abstractions` and its hosting options
   ([ADR-1500](1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)).
6. **`ValidateAsync` only looks the key up.** The replay check reads the record. A present record fails validation with
   the code `token_replayed` and the reason `"The logout token has already been handled."`. Validation never adds the
   key, so a token whose delivery failed validates again on the OP's retry. The record is NCode.Coordination's, not
   NCode.Jose's `IReplayCache`, whose one operation adds a key and so cannot look a key up without recording it.
7. **`TryRecordHandledAsync` records the key.**
   `ValueTask<bool> TryRecordHandledAsync(ClientRegistration registration, LogoutTokenValidationResult result, CancellationToken cancellationToken)`
   on the validator creates the record, which expires at `ExpiresAt` plus the 5-minute skew, the last instant the token
   could validate, held to the store's longest time to live. It returns `true` when it created the record and `false`
   when the record was already present (a concurrent delivery recorded it) or the expiry has passed. It throws
   `ArgumentNullException` for null arguments and `ArgumentException` for a result whose `IsValid` is `false`. The `Try`
   prefix follows NCode.Jose's `IReplayCache.TryAddAsync`. The method lives on the validator, not on the result or a new
   service, so the result stays plain data that consumers and test doubles construct, and the key scheme and the skew
   stay in the one class that both looks them up and records them.
8. **The caller's order is fixed.** Validate, end the sessions, `TryRecordHandledAsync`, then answer `200`. When ending
   the sessions fails, the caller answers `400` without recording, so the OP retries (Back-Channel Logout §2.8) and the
   retry validates again.
9. **The result carries what the caller needs.** `LogoutTokenValidationResult` has `Payload`, `Issuer` (the verified
   `iss`, non-null when valid, so recording needs no discovery call and cannot throw `OpenIdProviderException` after the
   sessions are ended), `TokenId` (the `jti`), `ExpiresAt`, `Subject`, `SessionId`, `FailureCode`, `FailureReason` and
   `IsValid`, shaped like `IdTokenValidationResult`. The request is
   `LogoutTokenValidationRequest { required string LogoutToken }`, which mirrors `IdTokenValidationRequest`, so fields
   can be added without a signature change. An invalid token is data, in the errors-as-data style of ADR-1285; a
   provider failure still throws `OpenIdProviderException`, and cancellation still throws `OperationCanceledException`.
10. **Matching is the BFF's.** Matching `iss`, `sub` and `sid` against a recent ID token (§2.6 steps 9 to 11) belongs to
    the BFF's session lookup, not the protocol client.
11. **Concurrent deliveries are harmless.** Deliveries of one token before it is recorded both validate. Ending sessions
    is idempotent, and at most one `TryRecordHandledAsync` returns `true`.

## Options considered

- **A mode on `IIdTokenValidator`.** A logout token follows different claim rules, so the ID-token contract would need
  conditional requirements. Rejected.
- **Leaving the replay check to the BFF.** Every consumer would re-implement §2.6 step 8, and the design and ADR-1285
  put the check in the protocol client. Rejected.
- **A 2-minute maximum lifetime.** It matches the specification's preference but is too strict for OPs that issue
  longer-lived logout tokens. Rejected.
- **Recording during validation (validate once).** A delivery the client failed to handle is refused as a replay on the
  OP's retry, and the sessions are never ended. Rejected.
- **A commit operation on the result.** The result would hold the key set and the registration, and it would stop being
  plain data that consumers and test doubles construct. Rejected.
- **A separate replay service.** The validator and the service would have to agree on the key and the skew, two
  contracts for one fact. Rejected.
- **Chosen: validation looks the key up, and `TryRecordHandledAsync` on the validator records it after the client
  handles the token.**

## Consequences

- A consumer calls `ILogoutTokenValidator` when the OP posts a logout token and reads `LogoutTokenValidationResult`. A
  delivery the client failed to handle validates again when the OP retries it, and a handled token is refused.
- A caller that validates a token calls `TryRecordHandledAsync` after it handles the token, or the token validates again
  until its replay window passes. The BFF follows the order of point 8.
- A replay is refused on every node of the cluster that shares the records, and the store holds an entry only for the
  window in which its token could still validate.
- Two deliveries of one token that run at the same time can both end the sessions; that is idempotent.

## References

- [ADR-1500](1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)
  — implementation packages depend only on abstractions
- [ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)
  — coordination needs
- [ADR-1285](1285-the-protocol-client-is-a-framework-free-library-over-the-familys-jose-stack-and-named-key-rings.md) —
  the protocol client
- [ADR-1273](1273-the-protocol-client-validates-id-tokens-and-their-token-hashes-under-openid-connect-core.md) —
  ID-token validation and the signature policy
- [ADR-1280](1280-the-protocol-client-validates-and-decrypts-every-provider-issued-jwt-through-one-core-under-registered-algorithms.md)
  — the shared provider-JWT core and decrypting a logout token
- OpenID Connect Back-Channel Logout 1.0 §2.4 (logout token), §2.6 (logout token validation), §2.8 and §4 (security
  considerations)
- Issue #123
- [Issue #349](https://github.com/NCodeGroup/Identity/issues/349)
- [Issue #1135](https://github.com/NCodeGroup/Identity/issues/1135)
