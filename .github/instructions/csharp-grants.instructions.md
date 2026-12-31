---
description: "NCode.Identity C# conventions for client authentication, stored grants, sessions and subjects."
applyTo: "src/NCode.Identity.OpenId.Authentication*/**/*.cs,src/**/*Grant*.cs,src/**/*Session*.cs"
---

# C# conventions: grants

NCode.Identity's rules for client authentication, stored grants, sessions and subjects. They add to
[`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and precedence they share.

- 👁 **A client authenticates only with its registered method, and its type is that one fact.** The registered
  `token_endpoint_auth_method` (RFC 7591 §2; `client_secret_basic` when none is registered) is the only method that
  authenticates a client at every endpoint that authenticates clients, and `token_endpoint_auth_methods_supported` is
  only the platform/team/tenant/profile **ceiling** over it — never a list of alternatives. Authenticate a client only
  through `IClientAuthenticationService`, which enforces this; a new `IClientAuthenticationHandler` authenticates only a
  client registered for its method (the `CommonClientAuthenticationHandler` base does). Anything that provisions a
  client registers its method explicitly — a public client registers `none`. The authorization endpoint **identifies**
  the client by `client_id` and never authenticates it, so a rule there reads the type the client is registered as —
  `IsRegisteredAsConfidential` — and the same validation reads the same fact when it runs at the pushed authorization
  request endpoint; an endpoint that authenticated the client (the token endpoint redeeming a grant) reads
  `OpenIdClient.IsConfidential`, which agrees with it. Never treat a client registered as confidential as having
  authenticated. See
  [ADR-1145](../../docs/decisions/1145-a-client-authenticates-only-with-its-registered-method-which-a-registered-descriptor-names.md)
  and
  [ADR-1144](../../docs/decisions/1144-authorization-codes-are-bound-to-an-s256-pkce-challenge-unless-an-attested-client-uses-the-nonce.md).
- 👁 **A credential with a stored grant is spent through `IPersistedGrantService.ConsumeOnceOrDefault`, after every
  check passes and before its effect.** A refused request leaves it usable. A coordination occurrence is for single-use
  state with no durable row. See
  [ADR-1192](../../docs/decisions/1192-dynamic-client-registration-rides-the-client-and-grant-stores-authorized-by-single-use-initial-access-tokens.md).
- 👁 **Every grant that issues tokens for a subject validates it before it spends its credential.** A token grant sends
  `ValidateSubjectAuthenticationCommand` through `TokenGrantSubjectValidation` from its
  `ValidateTokenGrantCommand<TGrant>` handler, an out-of-band approval sends it with no request, and a stored credential
  issued to a client (an authorization code, a device code, an `auth_req_id`) is redeemed only by that client.
  `ValidateAsync` throws the refusal; token exchange reads it with `GetErrorOrDefaultAsync` and answers
  `invalid_request`, the code RFC 8693 §2.2.2 gives a refused `subject_token`. The end user's standing (a blocked
  principal, a disabled or deleted local account) is `ValidateSubjectStandingCommand`, which every
  `ValidateSubjectAuthenticationCommand` includes, the interactive sign-in sends before it creates a session, and the
  authorization request answers with `access_denied` instead of a login challenge; a capability with its own reason to
  refuse an end user adds a `ValidateSubjectStandingCommand` handler with `TryAddEnumerable`. See
  [ADR-1225](../../docs/decisions/1225-every-grant-that-issues-tokens-for-a-subject-validates-it.md) and
  [ADR-1229](../../docs/decisions/1229-a-blocked-disabled-or-deleted-end-user-loses-its-sessions-and-is-refused-with-access-denied.md).
- 👁 **A refresh-token rotation spends the presented token and stores its successor in one unit of work**
  (`ITokenService.RotateRefreshTokenAsync` over `IPersistedGrantService.ReplaceOnceOrDefault`), after every check and
  before any token is minted. A spend that loses to a spend or a revocation is answered as a reuse, and one that loses
  to a write that left the grant active reads the grant again. `RefreshTokenRotationRequirement` decides whether a token
  rotates. A successor stored in a later unit of work can escape the loser's lineage revocation. See
  [ADR-1216](../../docs/decisions/1216-a-refresh-token-rotates-unless-it-is-bound-and-rotation-spends-it-with-its-successor-atomically.md)
  and
  [ADR-1217](../../docs/decisions/1217-a-reused-refresh-token-revokes-its-family-unless-it-is-a-retry-within-an-opt-in-interval.md).
- 👁 **A revocation wins a lost race.** Revoke grants through `IPersistedGrantService` (`SetRevokedOnceAsync`,
  `RevokeWhereAsync`, `RevokeByRefreshTokenLineageAsync`), which read again in a new unit of work and retry, never
  through `IGrantStore.RevokeWhereAsync` and a save of your own; a revocation does not depend on what its caller read,
  so the server retries it instead of answering `412`. See
  [ADR-1222](../../docs/decisions/1222-a-grant-is-changed-by-a-read-modify-write-and-a-revocation-that-retry-a-lost-race.md).
- 👁 **Change a stored grant's payload with the read-modify-write
  `IPersistedGrantService.UpdatePayloadAsync(…, update, …)`, never by writing a payload computed from an earlier read.**
  The service applies `update` to the grant as stored under that read's concurrency token and again after a lost race,
  so `update` decides from its argument and returns `null` when the stored grant does not need the change. See
  [ADR-1222](../../docs/decisions/1222-a-grant-is-changed-by-a-read-modify-write-and-a-revocation-that-retry-a-lost-race.md).
- 👁 **When a request and a background pass can both act on one record, the caller whose write claims it acts.**
  `RevokeSessionOnceAsync` returns the session grant as this call revoked it, or `null` when another caller did, in the
  unit of work that also revokes the grants issued under it, so a failure after the claim leaves no token active, and
  only that caller terminates an ended session. See
  [ADR-1223](../../docs/decisions/1223-a-session-that-ends-unused-is-terminated-once-in-the-background.md). Every path
  that terminates a named session goes through `ISessionService`, which claims the session this way before it dispatches
  `OnSessionTerminatedCommand`; never dispatch the command for a named session yourself, and revoke a subject's grants
  before a subject-wide dispatch. A termination notifies the clients that the claimed grant lists, never the clients an
  earlier read listed, and a subject-wide termination claims every unrevoked session, an ended one included
  ([ADR-1112](../../docs/decisions/1112-every-end-of-a-session-runs-one-termination-seam-once-revoking-the-grants-issued-under-it.md)).
- 👁 **Background work that runs protocol machinery in a tenant creates its context with
  `IOpenIdContextFactory.CreateForBackgroundAsync` in its own DI scope.** The context has no endpoint, connection or
  user, and it is disposed before the scope. See
  [ADR-1223](../../docs/decisions/1223-a-session-that-ends-unused-is-terminated-once-in-the-background.md).
- 👁 **Read a stored grant's payload through `IPersistedGrantService` or `IGrantPayloadProtector`, never from
  `ProtectedPayload` directly.** A grant's `ProtectedPayload` is an `nce1.` envelope over the schema-versioned document
  (`$ver`, `$payload`), so reading it as the payload yields no members and throws for a `required` one; a session
  listing that did so failed for every stored session. See
  [ADR-1220](../../docs/decisions/1220-an-end-user-session-is-a-grant-keyed-by-its-sid-bounded-by-idle-and-absolute-lifetimes.md)
  and
  [ADR-1235](../../docs/decisions/1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md).
