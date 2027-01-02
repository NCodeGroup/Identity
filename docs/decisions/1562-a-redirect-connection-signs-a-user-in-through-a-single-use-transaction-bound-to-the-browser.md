# 1562. A redirect connection signs a user in through a single-use transaction bound to the browser

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group
- **Refines:** [project-template ADR-0129](project-template/0129-browser-facing-requests-are-safe-by-construction.md)
- **Supersedes:** [project-template ADR-0129](project-template/0129-browser-facing-requests-are-safe-by-construction.md), decision 2, for the connection callback and for the login page that begins a redirect sign-in

## Context

A connection of an upstream provider signs its users in on the provider's own pages: the browser leaves for the provider
and comes back with a response.
[ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md) gives a tenant
the connection, its registered strategy and the open vocabulary of sign-in methods, and defines `password` alone. The
interactive surface verifies a password, resolves the principal, creates the session and returns to the parked
authorization request
([ADR-1062](1062-the-op-serves-an-opt-in-interactive-sign-in-and-consent-surface-with-a-pluggable-credential-verifier.md)).
Sending the browser away and trusting what it brings back are a second kind of sign-in, with an attacker the password
form does not have.

The forces:

- **Two protocols, one round trip.** OpenID Connect and SAML 2.0 each send the browser out with a value that must come
  back (`state`, `RelayState`) and return a response to an address registered at the provider. What differs is how the
  request is built and how the response is judged.
- **The response arrives from outside.** Anyone can make a browser open the callback address. A response must belong to
  a sign-in this server started, in this browser, through this connection, and must count once on every replica (RFC
  6749 §10.12, RFC 9700 §4.7).
- **Several providers in one tenant.** A malicious or compromised provider can try to have another provider's response
  accepted as its own, or the reverse: the mix-up attack of RFC 9700 §4.4.
- **The cookie rules.** The cookies that hold a sign-in are host-only, named for their tenant and `SameSite=Lax` or
  `Strict`
  ([ADR-1193](1193-the-interactive-surface-uses-the-tenant-route-host-only-cookies-and-one-shared-single-page-bundle-helper.md),
  [project-template ADR-0129](project-template/0129-browser-facing-requests-are-safe-by-construction.md)), and a
  provider that posts its response makes a cross-site `POST`, on which a browser sends no `Lax` cookie.
- **Package names are permanent**, and "OpenID Federation" names a specification of its own, OpenID Federation 1.0, that
  these connections do not implement.

The decision is right if each protocol is one strategy class that never touches a cookie, a session or the coordination
store, and if a callback that no pending sign-in of the browser explains is refused before any value the provider sent
is read.

## Decision

**A strategy whose provider signs the user in declares the sign-in method `redirect` and implements two steps, begin and
complete. The interactive surface owns everything between them: the addresses, a server-side transaction that is taken
once and that only the browser that started it can open, and the finalization every sign-in runs.**

### 1. The seam

`ConnectionSignInMethods.Redirect`, `redirect`, is the sign-in method of `oidc` and `saml` alike, so the pages and
`IConnectionResolver.GetAllowedAsync` find their connections without naming a protocol. A strategy that declares it
implements `IRedirectConnectionStrategy`, which extends `IConnectionStrategy` and lives beside it in
`NCode.Identity.OpenId.Abstractions`, namespace `NCode.Identity.OpenId.Connections`. The host refuses to start when a
strategy declares the method without the interface.

| Member | Contract |
| --- | --- |
| `StateParameterName` | The callback parameter that carries the surface's state back: `state` or `RelayState` |
| `AcceptsFormPost` | Whether the provider posts its response, as SAML 2.0's HTTP-POST binding does |
| `BeginAsync` | Takes the resolved connection, the callback address, the state and the freshness the parked request asks for (`prompt=login`, `max_age`); returns the address to redirect the browser to and one JSON object to keep, such as a nonce and a PKCE verifier |
| `CompleteAsync` | Takes the resolved connection, the callback address, the kept object and the callback's parameters; returns an `UpstreamIdentity` ([ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md)) or a failure reason |

A strategy returns what the provider asserted, never a `ClaimsPrincipal`: the server builds the principal, so no
strategy can stamp a claim the server owns. Every credential and every outbound call of a step follows
[ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md).

### 2. The addresses

- `POST {tenant route}/account/connections/{name}/start` begins a sign-in. It is a form post with the antiforgery token.
- `{tenant route}/account/connections/{name}/callback` completes it. It answers `GET`, because the provider redirects
  the browser to it (RFC 6749 §4.1.2), and `POST` only for a strategy whose `AcceptsFormPost` is set. Its protection is
  the transaction, not antiforgery.

`{name}` is the connection's `Name`, and the callback address sent to the provider is built from the tenant's stored
issuer ([ADR-1165](1165-a-tenants-stored-issuer-is-its-single-origin-and-its-mtls-alias-a-routed-second-host.md),
[ADR-1365](1365-no-url-the-server-publishes-or-compares-takes-its-origin-from-the-requests-host.md)), so it never
depends on the request's `Host`. The name is chosen by the operator and immutable, so the address can be registered at
the provider before the connection exists. Each connection has an address of its own, which is the mix-up defense of RFC
9700 §4.4.2.2, and an `oidc` connection also checks the response's `iss` (RFC 9207 §2.4): a response whose `iss` differs
from the connection's issuer is refused, and so is one without `iss` from a provider whose metadata says it sends it.

Both routes belong to the interactive surface's endpoint group: they resolve the tenant first, count on the
`interactive-authentication` rate-limit surface
([ADR-1246](1246-rate-limits-are-registered-descriptors-counted-in-shared-coordination-counters.md)), carry the
front-channel marker
([ADR-1256](1256-every-page-the-server-writes-has-a-strict-content-security-policy-and-is-framed-only-by-design.md)) and
are never cached.

Two `GET` requests of the surface change state, which
[project-template ADR-0129](project-template/0129-browser-facing-requests-are-safe-by-construction.md) decision 2
refuses elsewhere: the callback, which RFC 6749 §4.1.2 reaches by a redirect, and the login page that begins a sign-in
(section 3), which the authorization endpoint's login challenge reaches by a redirect. The callback changes nothing
without a pending transaction that only the browser that started it can open, and the login page's `GET` creates a
transaction and its cookie alone.

### 3. How a request selects a redirect connection

- The sign-in pages offer the client's allowed redirect connections as buttons beside the password form, in name order.
  Each button posts to its connection's start address.
- A request that names a redirect connection, with `connection` or the first `idp:<name>` of its `acr_values`, begins
  that sign-in from the login page's `GET` and shows no picker. The `GET` creates nothing but the transaction. When the
  login page's address carries an error code, it shows the page instead, so a failed sign-in never loops.
- A `default_connection` that names a redirect connection, or a redirect connection that is the only one allowed, puts
  its button first and begins nothing. A client that wants no picker names the connection in its request.

A start is refused when the connection is disabled or the client's `allowed_connections` does not list it, as
[ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md) says for every
sign-in, and when the return address is not local.

### 4. The transaction

- **State.** 32 random bytes in base64url, 43 characters, minted for each start; it fits the 80 bytes SAML 2.0 allows
  `RelayState`.
- **Record.** One NCode.Coordination record in the tenant's keyspace
  ([ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md)),
  under the requirement `identity.redirect-sign-in`, created only while absent. Its key is derived from the state with
  HKDF-SHA-256, so the store never holds the state.
- **Content.** The connection's identifier, the return address, the page's language and the strategy's kept object,
  encrypted with AES-256-GCM under a key that HKDF-SHA-256 derives from the browser's secret and the state, with the
  record's key as associated data. The store, and anyone who reads it, sees no nonce, no PKCE verifier and no return
  address.
- **Browser binding.** The browser's secret is 32 random bytes in the cookie
  `__Host-NCode.Identity.Interactive.RedirectSignIn`: `Secure`, `HttpOnly`, `SameSite=Lax`, named for its tenant as
  [ADR-1193](1193-the-interactive-surface-uses-the-tenant-route-host-only-cookies-and-one-shared-single-page-bundle-helper.md)
  decision 5 says. Sign-ins that overlap in one browser, such as two tabs, share the secret, and each start renews the
  cookie's age. The cookie authorizes nothing by itself.
- **Lifetime.** `InteractiveAuthentication:RedirectSignInLifetime`, 15 minutes by default and between 1 and 30, which is
  also the default of `continue_authorization_lifetime`: a transaction that outlives the parked request it returns to
  has nowhere to go.

### 5. The callback

The surface runs these checks in order, and hands nothing to the strategy until all have passed:

1. The state parameter is present once, and the browser sent the cookie. Otherwise the callback is refused and the
   record is left alone.
2. The record is taken: read and removed in one atomic step, before it is decrypted. A state therefore counts once on
   every replica, and a browser that holds another secret spends the transaction and learns nothing.
3. The content decrypts under the browser's secret.
4. The transaction's connection is the one the address names, and it is still enabled and allowed to the client.

A posted response crosses sites, so the browser sends no `Lax` cookie with it. The surface answers a cross-site `POST`
that carries no cookie with a page that posts the same fields, HTML-encoded, to the same address once, from the server's
own origin, with its script allowed by hash
([ADR-1256](1256-every-page-the-server-writes-has-a-strict-content-security-policy-and-is-framed-only-by-design.md)) and
a button for a browser without scripts. The second `POST` is same-site and carries the cookie; one that still carries
none is refused.

### 6. The finalization

The server builds the principal from the `UpstreamIdentity`
([ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md)) and then
runs the steps the password sign-in runs, in one shared implementation: principal resolution and linking, the end user's
standing
([ADR-1229](1229-a-blocked-disabled-or-deleted-end-user-loses-its-sessions-and-is-refused-with-access-denied.md)), the
second factor the connection's settings require
([ADR-1566](1566-a-second-factor-is-a-registered-kind-that-a-sign-in-asks-for-through-one-seam.md)), the session, the
session cookie and the redirect to the return address, which must still be local.

- A requirement of a second factor, `mfa_required` or `email_mfa_required`, binds a redirect connection as it binds a
  local one, because no scope beneath the one that sets it can lift it
  ([ADR-1566](1566-a-second-factor-is-a-registered-kind-that-a-sign-in-asks-for-through-one-seam.md) decision 12). Such
  a sign-in has no local account to hold an authenticator, so it is refused with `access_denied` under `mfa_required`,
  and under `email_mfa_required` where the registered challenge cannot reach the identity.
- A provider's redirect reaches the callback as a navigation from the provider's site, and a browser sends no
  `SameSite=Strict` cookie to an address that such a navigation is redirected to. Where the sign-in is held for a second
  factor, or for the enrollment of one (ADR-1566 decision 8), the callback of a `GET` response therefore answers with a
  page of its own that refreshes to the code page, the chooser or the enrollment page, with a link for a browser that
  does not refresh, so the surface itself starts that navigation and the pending sign-in's cookie travels with it.
- `auth_time` is the time the provider asserts, never later than the callback, and otherwise the callback's time. The
  provider is asked to authenticate afresh when the parked request asks for it, and a response older than `max_age`
  fails.
- A provider can say when the user's session with it ends, as SAML 2.0's `SessionNotOnOrAfter` does. The session created
  here then ends no later, whatever `session_absolute_lifetime` allows.

### 7. Failures

A failure the transaction explains returns the browser to the login page with the return address and one of the page's
own error codes: `connection_failed`, or `connection_unavailable` for a connection that is disabled or not allowed. A
callback that no transaction explains gets the surface's error page and the code `sign_in_expired`. The provider's
`error`, `error_description` and every other text it sent go to no page, header or audit record; the server logs the
connection and a reason of its own vocabulary, and records the outcome as the audit event `subject.authentication`.

### 8. The packages

- The contracts are in `NCode.Identity.OpenId.Abstractions`, with the rest of the connection vocabulary.
- The addresses, the transaction, the buttons and the finalization are in
  `NCode.Identity.OpenId.Authentication.Interactive`, which owns the pages, the cookies and the session they need. A
  host that registers no redirect strategy has no connection that reaches them.
- Each protocol is one opt-in implementation package named for its technology
  ([ADR-1500](1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)
  decision 2): `NCode.Identity.OpenId.Connections.OpenIdConnect` and `NCode.Identity.OpenId.Connections.Saml`. It
  references abstractions alone, so a host without the interactive surface can still register a strategy to accept its
  provider's tokens
  ([ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md)).

## Options considered

- **One ASP.NET Core remote authentication handler per connection, such as the framework's OpenID Connect handler.**
  Rejected: a scheme is registered at startup and a connection is created at run time in a tenant's data; the handler
  brings a second JOSE stack
  ([ADR-1285](1285-the-protocol-client-is-a-framework-free-library-over-the-familys-jose-stack-and-named-key-rings.md))
  and keeps the round trip in a Data Protection cookie, whose single use is a check of one replica.
- **The transaction in an encrypted cookie.** Rejected: a cookie can be replayed until it expires, so single use needs
  server state anyway, and each pending sign-in adds a cookie to every request.
- **The transaction encrypted under the tenant's master key.** Rejected: it hides the content from the store but not
  from another browser, so the binding would be a separate check, and it can reach a key management service on each
  start.
- **One callback address for the tenant.** Rejected: the state alone would name the connection, the mix-up defense would
  rest on `iss`, which only some OpenID providers send, and SAML 2.0 could not tell its providers' addresses apart.
- **The connection's identifier in the address.** Rejected: the identifier exists only after the create, while a
  provider asks for the address before it issues the client id the create needs.
- **A `SameSite=None` cookie for posted responses.** Rejected:
  [project-template ADR-0129](project-template/0129-browser-facing-requests-are-safe-by-construction.md) allows a cookie
  of a sign-in only `Lax` or `Strict`, and one self-posting page keeps the rule.
- **A `SameSite=Lax` cookie for a sign-in held for its second factor.** Rejected: it would loosen the cookie of every
  second factor, the password's too, where one page of the surface's own keeps it `Strict`.
- **Beginning a sign-in for a default or only connection.** Rejected: a user who has just signed out would be signed
  straight back in by the provider's session, with no page that says where they are going.
- **A package pair of its own for the redirect pipeline.** Rejected: it would need the surface's cookies, pages and
  finalization, so the surface would publish a seam that only that package consumes. `NCode.Identity.OpenId.Federation`
  is refused as a name because it claims OpenID Federation 1.0.
- **Two steps behind the connection strategy, with a server-side transaction the surface owns.** Chosen: each protocol
  is a strategy, and the security of the round trip has one implementation.

## Consequences

- An operator registers `{issuer}/account/connections/{name}/callback` at the provider, and deleting a connection and
  creating another of the same name keeps the address.
- A replayed, expired, foreign or invented callback costs one store operation and no cryptography on a provider's value.
- A coordination store that cannot answer fails the sign-in; it never falls back to an unbound callback.
- A user who takes longer than the lifetime at the provider starts again.
- A provider that posts its response costs one more round trip inside the browser.
- A tenant that sets `mfa_required` signs no user in through a redirect connection, and one that sets
  `email_mfa_required` alone signs a user in only where the registered challenge can reach that user.
- A smell that this is wrong: a strategy that asks for the `HttpContext`, or a protocol that needs a third step.

## References

- Issues [#1417](https://github.com/NCodeGroup/Identity/issues/1417),
  [#1430](https://github.com/NCodeGroup/Identity/issues/1430) and
  [#1434](https://github.com/NCodeGroup/Identity/issues/1434).
- [ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md): A tenant
  signs users in through named connections, and a local account belongs to one
- [ADR-1062](1062-the-op-serves-an-opt-in-interactive-sign-in-and-consent-surface-with-a-pluggable-credential-verifier.md):
  The OP serves an opt-in interactive sign-in and consent surface with a pluggable credential verifier
- [ADR-1193](1193-the-interactive-surface-uses-the-tenant-route-host-only-cookies-and-one-shared-single-page-bundle-helper.md):
  The interactive surface uses the tenant route, host-only cookies and one shared single-page bundle helper
- [ADR-1290](1290-the-bff-keeps-each-session-as-an-encrypted-server-side-record-under-a-cookie-handle.md): The BFF keeps
  each session as an encrypted server-side record under a cookie handle — the login transaction whose keys and atomic
  take this record follows
- [ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md):
  The hosts compose NCode.Coordination through one package that binds the configured provider and requires each need's
  guarantees
- [ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md): A
  connection owns its upstream credentials as secrets and fetches provider documents on use
- [ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md): A
  connection maps only listed claims and vouches for emails only in its trusted domains
- [ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md): An upstream
  token selects its connection by issuer and counts only for opted-in uses
- [ADR-1566](1566-a-second-factor-is-a-registered-kind-that-a-sign-in-asks-for-through-one-seam.md): A second factor is
  a registered kind that a sign-in asks for through one seam
- [project-template ADR-0129](project-template/0129-browser-facing-requests-are-safe-by-construction.md): Browser-facing
  requests are safe by construction
- [RFC 6749](https://www.rfc-editor.org/rfc/rfc6749) §4.1.2 and §10.12,
  [RFC 9207](https://www.rfc-editor.org/rfc/rfc9207) and [RFC 9700](https://www.rfc-editor.org/rfc/rfc9700) §4.4 and
  §4.7.
- [SAML 2.0 Bindings](https://docs.oasis-open.org/security/saml/v2.0/saml-bindings-2.0-os.pdf) §3.4.3 and §3.5.3:
  `RelayState` is at most 80 bytes.
- [OpenID Federation 1.0](https://openid.net/specs/openid-federation-1_0.html): the specification the package names
  avoid.
