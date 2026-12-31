# 1576. A SAML assertion is a presented token that the SAML bearer grant spends once

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

An application that lives in a SAML world can hold an assertion about its user and need this server's tokens to call an
API. Two grants carry one: token exchange takes it as a `subject_token` of the type
`urn:ietf:params:oauth:token-type:saml2` (RFC 8693 §3), and the SAML bearer grant takes it as an `assertion` (RFC 7522
§2.1). [ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md) decides
how an upstream token selects its connection, who may present it and what it buys, with a seam,
`IPresentedTokenStrategy`, that names no format.

The forces:

- **An assertion is not a JWT.** Its audience is a condition, its expiry can stand in two places, and its
  `SubjectConfirmation` names the party and the address it was delivered to. RFC 7522 §3 gives rules for a grant's
  assertion; RFC 8693 gives none for an exchange.
- **A sign-in's assertion is within a client's reach.** An application that is itself a SAML service provider holds the
  assertion its users signed in with, addressed to that application.
- **Providers make long-lived assertions.** Entra ID's are valid for 70 minutes, where the JWT bearer grant accepts 5.
- **XML costs more to judge than a JWT.** The token endpoint is open to every client, so the work before a refusal has
  to be bounded.
- **One reader.** [ADR-1573](1573-the-saml-strategy-reads-only-the-octets-a-verified-signature-covers.md) makes a
  verified signature the only way to a value.

The decision is right if an assertion buys exactly what a JWT of the same provider buys, and if no assertion made for a
browser sign-in at this server works at the token endpoint.

## Decision

**The `saml` strategy implements `IPresentedTokenStrategy`, so a SAML assertion is a presented token under every rule of
[ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md): the connection
opts in by use, the issuer selects it, and its keys, mapping and audiences judge it. This record adds how SAML's own
parts are read. The SAML bearer grant accepts a single-use assertion addressed to this tenant that lives, by default, at
most 5 minutes.**

### 1. The token

- The value is the base64url, unpadded, of one `Assertion` element in UTF-8, as RFC 7522 §2.1 and RFC 8693 §3 say.
  Another alphabet, padding, white space, a `Response` around the assertion and an `EncryptedAssertion` are refused: an
  encrypted one shows no issuer to select a connection by.
- The bounds of [ADR-1573](1573-the-saml-strategy-reads-only-the-octets-a-verified-signature-covers.md) section 1 apply.
  The size, 256 KiB of decoded octets by default, is judged first, from the value's length, before anything is decoded.
- The unverified `Issuer` is read once, to select among the connections whose `entity_id` it equals. A token of an
  issuer that no connection names costs a parse and no outbound call.
- The assertion's own signature is required and verified, and every value is then read from its octets.

SAML 1.1 (`urn:ietf:params:oauth:token-type:saml1`) is not accepted.

### 2. Rules for both grants

| Value | Rule |
| --- | --- |
| `Subject` | A `NameID` in the connection's `name_id_format` ([ADR-1574](1574-a-saml-sign-in-takes-one-solicited-signed-assertion-and-one-name-identifier-format.md) section 5) |
| `SubjectConfirmation` | At least one of the method `bearer`. One that has `holder-of-key` or `sender-vouches` alone is refused, as a JWT with `cnf` is |
| `IssueInstant` | Required, and not in the future |
| Conditions | `NotBefore` and `NotOnOrAfter` are kept, and a condition is judged as at a sign-in |
| `AudienceRestriction` | At least one, and each one is met; section 3 and section 4 say by what |

- A `NameQualifier`, when present, equals the provider's entity identifier. An `SPNameQualifier`, when present, equals
  an audience that meets an `AudienceRestriction` under section 3 or section 4, because a provider writes there the
  party it made the identifier for. A pairwise value made for that party differs from the one a sign-in gets, so it
  resolves to a second identity, which joins the first only through a trusted email
  ([ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md)).
- Times are judged with the client's effective `clock_skew`.
- `auth_time` is the earliest `AuthnInstant` of the assertion's `AuthnStatement` elements, and without one its
  `IssueInstant`, never later than the request. An `AuthnStatement` is not required, because RFC 7522 §3 asks for one
  only where the provider authenticated the user itself.
- The claims, the subject, the scopes, the token types, the missing refresh token and the descent claim
  `urn:ncode:identity:presented` are those of
  [ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md) sections 5
  and 6. A SAML assertion carries no `scope` that this server reads.

### 3. As a subject token

- **Audience.** Each `AudienceRestriction` lists the tenant's issuer, or an entry of the connection's `audiences` whose
  list names the client. For an application that is a SAML service provider, that entry is the application's own entity
  identifier at the provider.
- **No `saml` connection's entity identifier entitles anybody,** the selected connection's or another's of the tenant.
  An assertion that names one in an `AudienceRestriction` was made for a browser sign-in and is refused. A write that
  lists an address of that form
  ([ADR-1575](1575-a-saml-connection-trusts-its-providers-metadata-and-publishes-its-own.md) section 4) in `audiences`
  is refused, whether or not its connection exists.
- **Expiry.** The conditions' `NotOnOrAfter` is required. The `Recipient`, `InResponseTo` and `NotOnOrAfter` of the
  subject confirmation bound the delivery to the party that received the assertion, which is the client and not this
  server, so they are not judged.
- **Reuse.** It can be exchanged more than once while it is valid, as any subject token can, unless it has a
  `OneTimeUse` condition, which SAML 2.0 Core §2.5.1.5 gives to an assertion that is not kept for later use. Its `ID` is
  then recorded as section 4 says, until the conditions' `NotOnOrAfter` plus the clock skew, so it is exchanged once.
- **An assertion made for the grant.** One whose every audience names this tenant alone is refused when an enabled
  connection of its issuer lists `assertion`, so the grant alone spends it.
- **The actor.** An `actor_token` of the type `saml2` is refused: an actor is a party of this tenant.
  `requested_token_type` never yields an assertion, because this server issues none.

### 4. As a bearer grant

`urn:ietf:params:oauth:grant-type:saml2-bearer` is not in the default `grant_types_supported`, as the JWT bearer grant
is not, and works for a client that has it and a connection that lists `assertion`.

- **One handler.** The JWT and the SAML bearer grants are one handler in `NCode.Identity.OpenId.Authentication`, which
  serves each registered `BearerAssertionGrantType`: a grant type, the token type identifier its assertion has and the
  setting that bounds its lifetime. The strategy's package registers the SAML entry, so a host without the package
  neither accepts nor advertises the grant.
- **Client.** It authenticates and is confidential, though RFC 7522 leaves that optional.
- **Audience.** Every `Audience` names this tenant: its issuer or its token endpoint's published URL.
- **Confirmation.** One bearer confirmation has to pass, and the others are ignored. One without data passes. One with
  data passes when its `Recipient` equals the token endpoint's published URL, its `NotOnOrAfter` is present and not
  passed, and it has no `NotBefore`, so data without a `Recipient` never passes.
- **Lifetime.** The assertion has an expiry in its conditions or in the bearer confirmation that passed, and the
  earliest one it states counts. Measured from the earlier of `IssueInstant` and `NotBefore`, it is at most
  `saml2_bearer_assertion_max_lifetime`, a client setting of 5 minutes by default that merges with `Min`. An operator
  whose provider can't be set that low raises the value at the server.
- **Reuse.** The `ID` is recorded with the assertion's issuer in the replay cache under the tenant's partition, in the
  entry a sign-in writes
  ([ADR-1574](1574-a-saml-sign-in-takes-one-solicited-signed-assertion-and-one-name-identifier-format.md) section 4),
  until the expiry plus the clock skew. It is written after every other check and before a token is issued.
- **Response.** An access token alone.

A refusal is `invalid_request` for an exchange and `invalid_grant` for the bearer grant, with one description, and the
server logs the connection and the reason, never the assertion.

## Options considered

- **No SAML input: a client signs its user in again over OpenID Connect.** Rejected: a service that received an
  assertion has no browser to sign anyone in with, and these two grants are what the standards give it.
- **Accepting the assertion of this server's own browser sign-in at the token endpoint.** Rejected: it names this server
  only as a service provider, a captured response would then mint tokens without the browser, and the client that wants
  tokens can have them from the sign-in.
- **Judging the delivery bounds of a subject token.** Rejected: `Recipient` names the application's address, so the
  check would refuse every honest exchange, and the expiry of the delivery is usually 5 minutes where the assertion's
  own is an hour.
- **Making a subject token single-use.** Rejected: RFC 8693 §2.1 leaves a token's validity untouched by an exchange, and
  the JWT form is not single-use either.
- **A lifetime of an hour by default, to fit the providers' defaults.** Rejected: an assertion is a bearer credential
  that mints tokens, and one bound for both bearer grants is what an operator can reason about. An operator who has to
  raise it does so knowingly.
- **One lifetime setting for both bearer grants.** Rejected: raising it for a SAML provider would loosen the JWT grant
  for every client.
- **A handler of its own for the SAML bearer grant.** Rejected: everything after the validation is the same, and a
  second copy would drift.
- **A SAML assertion as client authentication** (RFC 7522 §2.2). Rejected: a client here is a client of this tenant and
  authenticates with its own key
  ([ADR-1102](1102-a-client-authenticates-with-a-single-use-jwt-assertion-signed-by-its-key-or-its-secret.md)), and
  nobody has asked an upstream provider to vouch for one.
- **Issuing SAML assertions.** Rejected: this server is a service provider of SAML and never an identity provider of it.

Chosen: the rules of a presented token, with SAML's parts mapped onto them.

## Consequences

- The grants need no change for SAML: a strategy, a registered grant type and a setting carry it.
- An application that is its own SAML service provider exchanges its users' assertions once its entity identifier is
  listed for its client.
- An operator who enables the bearer grant sets the provider's token lifetime to 5 minutes for this audience, or raises
  the bound.
- An assertion the provider would withdraw is accepted until it expires, because its signature is the only evidence.
- A smell that this is wrong: a grant handler that reads XML, or a rule for assertions that has no counterpart for a JWT
  and no line of RFC 7522 behind it.

## References

- [ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md): An upstream
  token selects its connection by issuer and counts only for opted-in uses
- [ADR-1573](1573-the-saml-strategy-reads-only-the-octets-a-verified-signature-covers.md): The SAML strategy reads only
  the octets a verified signature covers
- [ADR-1574](1574-a-saml-sign-in-takes-one-solicited-signed-assertion-and-one-name-identifier-format.md): A SAML sign-in
  takes one solicited, signed assertion and one name identifier format
- [ADR-1101](1101-token-exchange-issues-delegation-and-impersonation-tokens-from-tokens-the-tenant-issued.md): Token
  exchange issues delegation and impersonation tokens from tokens the tenant issued
- [ADR-1010](1010-settings-merge-as-ceilings-and-floors-unset-lists-restrict-nothing-and-a-secure-baseline-supplies-defaults.md):
  Settings merge as ceilings and floors, unset lists restrict nothing, and a secure baseline supplies defaults
- [RFC 7522](https://www.rfc-editor.org/rfc/rfc7522) §2.1 and §3, [RFC 7521](https://www.rfc-editor.org/rfc/rfc7521)
  §4.1 and [RFC 8693](https://www.rfc-editor.org/rfc/rfc8693) §2.1 and §3.
- [SAML 2.0 Core](https://docs.oasis-open.org/security/saml/v2.0/saml-core-2.0-os.pdf) §2.5.1.5: the `OneTimeUse`
  condition.
- [Entra ID: single sign-on SAML protocol](https://learn.microsoft.com/en-us/entra/identity-platform/single-sign-on-saml-protocol):
  an assertion's `NotOnOrAfter` is 70 minutes after its `NotBefore`.
