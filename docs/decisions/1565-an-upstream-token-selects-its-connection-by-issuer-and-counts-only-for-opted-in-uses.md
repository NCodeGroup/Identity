# 1565. An upstream token selects its connection by issuer and counts only for opted-in uses

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

A client can hold a token that an upstream provider issued and need one of this server's: an enterprise application
signs its user in at the company's provider and calls an API this tenant protects. Two grants carry such a token. Token
exchange (RFC 8693) takes it as the `subject_token`, and the JWT bearer grant (RFC 7523 §2.1) takes an assertion the
provider issued for this server. A connection already records which provider a tenant trusts to sign users in
([ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md)), and
[ADR-1101](1101-token-exchange-issues-delegation-and-impersonation-tokens-from-tokens-the-tenant-issued.md) keeps the
validation of a subject token behind `ISubjectTokenValidator`.

The forces:

- **Trust to sign a user in is not trust in every token.** At a sign-in the server receives the token over a channel it
  opened, with a nonce it chose. A presented token was issued for somebody else, at some other time, and any party that
  saw it can present it.
- **A token issued to another party.**
  [ADR-1101](1101-token-exchange-issues-delegation-and-impersonation-tokens-from-tokens-the-tenant-issued.md) lets a
  client exchange only a token issued to it or naming it in `aud`. A provider knows its own client identifiers, not this
  tenant's, so an equal `client_id` means nothing.
- **Several connections can trust one issuer**, as two applications registered at one provider do.
- **The issuer is unverified until the signature is.** It can select among connections the operator configured, and
  nothing more.
- **Providers type their tokens loosely.** RFC 9068 types an access token `at+jwt`, while many providers send `JWT` or
  no `typ`.
- **An assertion is a bearer credential that mints tokens,** so a captured one must not work twice
  ([ADR-1102](1102-a-client-authenticates-with-a-single-use-jwt-assertion-signed-by-its-key-or-its-secret.md)).

The decision is right if a connection created to sign users in accepts no presented token until its operator says so,
and if a client can present only a token that was meant for this server or for that client.

## Decision

**A presented token's `iss` selects one connection of the tenant, and that connection's keys, options and claim mapping
judge it. A connection accepts presented tokens only for the uses it lists, and a subject token only from a client that
the token's audience entitles. An `actor_token` is always the tenant's own. The JWT bearer grant accepts a single-use,
short-lived assertion addressed to this tenant, from an authenticated client.**

### 1. A connection opts in

A strategy that can judge presented tokens embeds the same object in its options, as the member `presented_tokens`:

```json
{
  "uses": ["subject_token", "assertion"],
  "audiences": { "api://partner-portal": ["portal-web", "portal-batch"] }
}
```

- `uses` is an open vocabulary ([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)) with two known values:
  `subject_token` for token exchange and `assertion` for a bearer assertion grant. It is empty by default, so a
  connection signs users in and accepts no token.
- `audiences` maps an audience the provider writes into its tokens to the client identifiers of this tenant that may
  present a token carrying it. An entry with an empty list is refused.

The seam is `IPresentedTokenStrategy`, which extends `IConnectionStrategy` in `NCode.Identity.OpenId.Abstractions`: it
names the token type identifiers it reads, reads the unverified issuer of a token, says whether a connection's options
name that issuer, and validates a token into an `UpstreamIdentity`
([ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md)).
`IPresentedTokenValidator`, in `NCode.Identity.OpenId.Authentication.Abstractions`, runs the selection and the checks
below for both grants, so another protocol's assertion is another strategy and no change to a grant.

### 2. The issuer selects, the connection's keys verify

`ISubjectTokenValidator`'s default reads the unverified `iss` of a subject token. A token of the tenant's own issuer is
judged by the issued-token policy ([ADR-1167](1167-the-server-validates-the-tokens-it-issued-under-one-policy.md)) and
by nothing else, also when a connection names that issuer. Any other token goes to the presented-token validator:

1. The candidates are the tenant's enabled connections whose options name exactly that issuer, whose `uses` list the
   use, whose effective `email_mfa_required` is not set, and which the client's `allowed_connections` allows. Neither
   grant can carry a second factor, so a connection that requires one accepts no presented token, as
   [ADR-1533](1533-an-end-user-verifies-an-email-address-resets-a-password-and-signs-in-with-a-second-factor-through-one-time-email-codes.md)
   has the password grant refused.
2. A request that names a connection with the `connection` parameter keeps that one alone. Among several connections for
   a subject token, the ones remain that let this client present the token, as section 4 says.
3. Exactly one must remain. None, or more than one, refuses the token.
4. The connection's keys, fetched as
   [ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md) says,
   verify the signature under an asymmetric algorithm. A key, or a key address, that the token's header carries (`jwk`,
   `jku`, `x5c`, `x5u`) is ignored.

An issuer that matches no connection causes no outbound call. An encrypted token has no readable issuer and is refused.

### 3. What a subject token must be

| Token type identifier | Accepted `typ` |
| --- | --- |
| `…:id_token` | `JWT`, or none |
| `…:access_token` | `at+jwt` |
| `…:jwt` | `JWT`, `at+jwt`, or none |

- `typ` is compared without its optional `application/` prefix, and any other value, such as `logout+jwt`, is refused. A
  provider whose access tokens carry no RFC 9068 type has them presented as `…:jwt`.
- `iss`, `sub`, `aud`, `exp` and `iat` are required, and the times are judged with the client's effective `clock_skew`.
- A token that carries `cnf` is refused, because the exchange proves no possession of the key it is bound to.
- A subject token can be exchanged more than once while it is valid: RFC 8693 §2.1 leaves its validity untouched by an
  exchange.
- A token typed `JWT`, or untyped, whose every `aud` value names this tenant, as section 6 says, is refused when an
  enabled connection of the tenant that names its issuer lists `assertion`: it is an assertion, which the JWT bearer
  grant alone spends, once.
- A token whose `sub` equals its `client_id` or `azp` names the provider's application acting for itself (RFC 9068
  §2.2), not an end user, and is refused, as token exchange refuses a client of the tenant that acts for itself
  ([ADR-1466](1466-a-client-is-its-own-principal-and-a-machine-client-acts-only-within-its-owning-node.md)).

### 4. Who may present it

This is the requester entitlement of
[ADR-1101](1101-token-exchange-issues-delegation-and-impersonation-tokens-from-tokens-the-tenant-issued.md) for a token
of another issuer. A confidential client may present the token when one value of its `aud` is

- the tenant's issuer, which the provider wrote for this server, or
- an entry of the connection's `audiences` whose list names the client.

The token's `client_id` and `azp` are the provider's names for its own clients and entitle nobody.

### 5. Delegation and the issued token

- **The actor.** An `actor_token` is validated by the tenant's issued-token policy alone and never reaches the
  presented-token validator: an actor is a party of this tenant, named in `act` for its resource servers.
- **`may_act`.** An upstream subject token authorizes an actor only when its `may_act` carries the tenant's issuer as
  `iss` beside the actor's `sub`. Without `iss` the subject is a name of the provider's.
- **`act`.** The chain an upstream token carries is not copied, because a resource server reads `act.sub` as a subject
  of this tenant.
- **The subject.** The claims pass through the connection's mapping, the identity is resolved, linked or provisioned as
  [ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md) says, and
  the subject passes the validation every grant runs
  ([ADR-1225](1225-every-grant-that-issues-tokens-for-a-subject-validates-it.md)).
- **The authentication time.** `auth_time` is the time the provider asserts, and otherwise the token's `iat`, never
  later than the request, so an old token never reads as a fresh authentication. The same holds for an assertion of the
  JWT bearer grant.
- **Scopes.** Only the scopes the request names and the client is allowed are issued. The token's `scope` is a list of
  the provider's scopes and grants nothing here.
- **Token types.** An access token or an ID token is issued. A request for a refresh token is `invalid_request`,
  whatever `token_exchange_allow_refresh_token` says: the server learns nothing when the provider ends the user's
  session, so the client comes back with a token that is still valid.
- **Descent.** A token issued from a presented token, by either grant, carries `urn:ncode:identity:presented` as `true`,
  a claim the server owns. An exchange whose `subject_token` carries it issues a token that carries it too and expires
  no later than that `subject_token`, and its request for a refresh token is `invalid_request`. No chain of exchanges
  therefore outlasts the first token issued from the provider's.

### 6. The JWT bearer grant

`urn:ietf:params:oauth:grant-type:jwt-bearer` is an `ITokenGrantHandler`. It is not in the default
`grant_types_supported`, as token exchange is not, so an operator enables it for the clients that need it
([ADR-1010](1010-settings-merge-as-ceilings-and-floors-unset-lists-restrict-nothing-and-a-secure-baseline-supplies-defaults.md)),
and a connection must list `assertion`.

- **Client.** The client authenticates and is confidential, though RFC 7523 leaves that optional: an assertion alone
  would let whoever captured it act as any client.
- **Selection.** The assertion selects its connection as a subject token does, by its issuer, the use and the
  `connection` parameter, and its keys verify it.
- **Audience.** Every value of `aud` names this tenant: its issuer or its token endpoint's published URL
  ([ADR-1365](1365-no-url-the-server-publishes-or-compares-takes-its-origin-from-the-requests-host.md)). An assertion
  that is also addressed to another server could be spent there. The connection's `audiences` do not apply.
- **Client binding.** When the assertion carries `client_id`, it equals the authenticated client's identifier, since an
  assertion addressed to this server names clients of this server. `azp` is ignored.
- **Type.** `typ` is `JWT` or absent.
- **Binding.** An assertion that carries `cnf` is refused, as a subject token that carries it is.
- **Lifetime.** `exp` and `iat` are required. The lifetime, measured as
  [ADR-1187](1187-a-client-signed-jwt-is-short-lived-its-lifetime-capped-from-its-earliest-asserted-start.md) measures a
  client-signed JWT, is at most `jwt_bearer_assertion_max_lifetime`, a client setting of 5 minutes by default that
  merges with `Min`.
- **Reuse.** `jti` is required and recorded, with the assertion's issuer and not with its connection, in NCode.Jose's
  `IReplayCache` under the tenant's partition until `exp` plus the clock skew, so two connections of one issuer cannot
  each spend it
  ([ADR-1102](1102-a-client-authenticates-with-a-single-use-jwt-assertion-signed-by-its-key-or-its-secret.md)). It is
  recorded after every other check and before a token is issued, so a refused request leaves the assertion unspent and a
  concurrent copy is refused on every replica.
- **Subject.** `sub` is the connection's subject, mapped, resolved and validated as in section 5.
- **Response.** An access token alone. RFC 7521 §4.1 expects no refresh token, and a new assertion is as cheap. The
  scopes are those the request names and the client is allowed; when the assertion carries `scope`, it narrows them,
  because it was written for this server.

### 7. Refusals

Every refusal of a presented token has one error code for its grant and one description, whichever check failed, so a
client learns nothing about the tenant's connections: `invalid_request` for token exchange, as RFC 8693 §2.2.2 requires,
and `invalid_grant` for the JWT bearer grant (RFC 7521 §4.1.1). The server logs the connection, when one was selected,
and the reason, never the token. A provider that cannot be reached refuses the token in the same way.

## Options considered

For the opt-in:

- **Accepting tokens from every connection.** Rejected: an operator who adds a sign-in button would also let every token
  of that provider mint tokens here.
- **A trusted-issuer resource apart from connections.** Rejected:
  [ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md) makes one
  resource of every authority, and the subject would resolve to a second identity.

For the entitlement:

- **Comparing the token's `client_id` or `azp` with the client's.** Rejected: the two servers name clients
  independently, so an equal name is a coincidence an attacker can arrange.
- **A list of audiences without clients.** Rejected: every client the connection is allowed for could then present a
  token that was issued to one of them, which is what
  [ADR-1101](1101-token-exchange-issues-delegation-and-impersonation-tokens-from-tokens-the-tenant-issued.md) forbids.
- **A list of audiences on each client.** Rejected: the audience is a fact of the provider, and a client's settings
  would repeat it for each connection.

For the selection:

- **Trying the keys of every connection.** Rejected: a token would cost one fetch per connection, and its meaning would
  depend on the order.
- **Requiring the `connection` parameter.** Rejected: it is a parameter outside RFC 8693, and the issuer already decides
  in every case but two registrations at one provider.

For the tokens:

- **Accepting an actor from a provider.** Rejected: `act` would name a party no resource server of the tenant can check.
- **Treating an issued token as any other of the tenant's.** Rejected: a client would exchange the access token it got
  for another, or for a refresh token, and never come back to the provider.
- **Refusing to exchange an issued token again.** Rejected: a resource server that receives it exchanges it to call the
  next one, which is what the grant is for.
- **Validating the token at the provider's introspection endpoint.** Rejected: it needs a credential and a call per
  request, and it leaks each exchange to the provider. It stays possible as a strategy of its own.
- **An unauthenticated client in the JWT bearer grant.** Rejected, as section 6 says.
- **The Identity Assertion JWT Authorization Grant draft (`oauth-id-jag+jwt`).** Not adopted while it is a draft: an
  assertion of that type is refused. The rules for `client_id` and `scope` in section 6 are its rules, so adopting it
  adds a type and its `resource` claim.

Chosen: the issuer selects, the connection opts in by use, and an audience names the clients that may present it.

## Consequences

- A token of a provider the tenant uses for sign-in alone is refused until an operator lists a use.
- An operator names client identifiers in a connection. They are soft references, as the names in `allowed_connections`
  are: an entry for a client that does not exist entitles nobody.
- Of several connections that accept one use for one issuer, a subject token selects the one that alone lets the client
  present it. Otherwise, as for every assertion, the request names the `connection`.
- A connection that requires the email second factor serves sign-in alone, whatever uses it lists.
- A provider that names its application under a `sub` of its own has that application's token provisioned as a
  principal, since no standard claim marks it.
- An access token that a provider revoked is accepted until it expires, because its signature is the only evidence.
- A user who has never signed in interactively is provisioned by the first exchange.
- A service that exchanges a token issued from a presented one gets no longer than that token has left.
- A smell that this is wrong: an audience whose client list repeats every client of the tenant, or a grant handler that
  reads a connection's options.

## References

- Issues [#1438](https://github.com/NCodeGroup/Identity/issues/1438) and
  [#1440](https://github.com/NCodeGroup/Identity/issues/1440).
- [ADR-1535](1535-a-tenant-signs-users-in-through-named-connections-and-a-local-account-belongs-to-one.md): A tenant
  signs users in through named connections, and a local account belongs to one
- [ADR-1101](1101-token-exchange-issues-delegation-and-impersonation-tokens-from-tokens-the-tenant-issued.md): Token
  exchange issues delegation and impersonation tokens from tokens the tenant issued
- [ADR-1102](1102-a-client-authenticates-with-a-single-use-jwt-assertion-signed-by-its-key-or-its-secret.md): A client
  authenticates with a single-use JWT assertion signed by its key or its secret
- [ADR-1167](1167-the-server-validates-the-tokens-it-issued-under-one-policy.md): The server validates the tokens it
  issued under one policy
- [ADR-1187](1187-a-client-signed-jwt-is-short-lived-its-lifetime-capped-from-its-earliest-asserted-start.md): A
  client-signed JWT is short-lived, its lifetime capped from its earliest asserted start
- [ADR-1225](1225-every-grant-that-issues-tokens-for-a-subject-validates-it.md): Every grant that issues tokens for a
  subject validates it
- [ADR-1466](1466-a-client-is-its-own-principal-and-a-machine-client-acts-only-within-its-owning-node.md): A client is
  its own principal, and a machine client acts only within its owning node
- [ADR-1533](1533-an-end-user-verifies-an-email-address-resets-a-password-and-signs-in-with-a-second-factor-through-one-time-email-codes.md):
  An end user verifies an email address, resets a password and signs in with a second factor through one-time email
  codes
- [ADR-1010](1010-settings-merge-as-ceilings-and-floors-unset-lists-restrict-nothing-and-a-secure-baseline-supplies-defaults.md):
  Settings merge as ceilings and floors, unset lists restrict nothing, and a secure baseline supplies defaults
- [ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md): A
  connection owns its upstream credentials as secrets and fetches provider documents on use
- [ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md): A
  connection maps only listed claims and vouches for emails only in its trusted domains
- [RFC 7521](https://www.rfc-editor.org/rfc/rfc7521) §4.1, [RFC 7523](https://www.rfc-editor.org/rfc/rfc7523) §2.1 and
  §3, [RFC 8693](https://www.rfc-editor.org/rfc/rfc8693) §2.1, §2.2.2, §4.1 and §4.4, and
  [RFC 9068](https://www.rfc-editor.org/rfc/rfc9068) §2.1 and §2.2.
- [Identity Assertion JWT Authorization Grant](https://datatracker.ietf.org/doc/draft-ietf-oauth-identity-assertion-authz-grant/),
  draft 06.
