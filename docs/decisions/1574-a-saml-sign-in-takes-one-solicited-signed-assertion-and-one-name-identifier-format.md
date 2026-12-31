# 1574. A SAML sign-in takes one solicited, signed assertion and one name identifier format

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

The `saml` strategy ([ADR-1572](1572-a-tenant-federates-over-openid-connect-or-saml-and-not-over-ws-federation.md))
signs a user in through the two steps of a redirect connection
([ADR-1562](1562-a-redirect-connection-signs-a-user-in-through-a-single-use-transaction-bound-to-the-browser.md)): it
begins with a request to the provider and completes with the provider's response.
[ADR-1573](1573-the-saml-strategy-reads-only-the-octets-a-verified-signature-covers.md) turns that response into a
`SamlAssertion` in which a trusted key signed everything the assertion says. What is left to decide is which signed
assertions sign a user in, and as whom.

The forces:

- **A signature says who wrote an assertion, not whom it is for.** The provider signs assertions for every application
  of the company. One written for another service, for another sign-in or for yesterday has an equally good signature.
- **SAML 2.0 allows a response nobody asked for.** In an unsolicited response, "IdP-initiated" sign-in, the provider
  posts an assertion that answers no request. Nothing ties it to the browser that delivers it, so an attacker can make a
  victim's browser deliver the attacker's assertion and work in the attacker's account.
- **The profile has rules of its own.** SAML 2.0 Profiles §4.1.4 lists what a service provider must check, and its
  approved errata change several of them.
- **SAML names a user in many ways.** A `NameID` has a format. A `persistent` one is opaque and never means another
  person, a `transient` one is new at every sign-in, and an email address or a user name can pass to another person.
  Google Workspace sends the primary email by default, and Entra ID sends the format the request asks for.
- **The identity is keyed by the subject alone,** within its connection
  ([ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md)). Two
  kinds of subject in one connection would share one key space.

The decision is right if an assertion signs in only the browser that asked for it, only here and only once, and if a
connection can never read one person's identifier as another's.

## Decision

**A sign-in is the service-provider-initiated Web Browser SSO profile: a request over HTTP-Redirect, answered over
HTTP-POST by a response to that request with exactly one assertion. The assertion, or the response around it, is signed;
an unsolicited response is refused. A connection accepts one name identifier format, `persistent` unless its operator
chooses another, and the name identifier's value is the subject.**

### 1. The request

`BeginAsync` returns the provider's HTTP-Redirect address with an `AuthnRequest`, deflated and encoded as SAML 2.0
Bindings §3.4.4.1 says, and `RelayState`, which is the state of the transaction.

| Part of the request | Value |
| --- | --- |
| `ID` | `_` and 32 random bytes in lower-case hexadecimal, kept in the transaction |
| `Issuer` | The connection's own entity identifier ([ADR-1575](1575-a-saml-connection-trusts-its-providers-metadata-and-publishes-its-own.md)) |
| `Destination` | The provider's address the request goes to |
| `AssertionConsumerServiceURL`, `ProtocolBinding` | The connection's callback address, and HTTP-POST |
| `NameIDPolicy` | The connection's format, with `AllowCreate` |
| `ForceAuthn` | `true` when the parked request has `prompt=login` or `max_age` |

The request asks for no authentication context, because a provider that cannot match one refuses the sign-in.

The query is signed when the connection has a key pair in its active window whose `use` is `sig`: `rsa-sha256` for an
RSA key, and the ECDSA algorithm of its curve for an EC key. When the provider's metadata sets `WantAuthnRequestsSigned`
and the connection has no such key, the sign-in fails with `credential_unavailable` before the browser leaves.

### 2. The response is solicited

A callback reaches the strategy only with a transaction that this browser started and that is taken once
([ADR-1562](1562-a-redirect-connection-signs-a-user-in-through-a-single-use-transaction-bound-to-the-browser.md)), so an
unsolicited response is refused before it is parsed. No option accepts one. A company's portal tile points at the
client's own sign-in address, or at any address of the client that needs a signed-in user; the client's request names
the connection, and the provider, which already knows the user, answers without a prompt.

### 3. What is checked

The checks run over the `SamlAssertion`, all of them, and the first that fails refuses the sign-in.

| Value | Rule |
| --- | --- |
| Signature | The assertion's, the response's or both; each one that is present verifies ([ADR-1573](1573-the-saml-strategy-reads-only-the-octets-a-verified-signature-covers.md) section 4) |
| Response `Status` | `Success` at the top level |
| Response `Destination` | Equals the callback address when present, and is required when the response is signed |
| Response `Issuer` | Equals the provider's entity identifier when present |
| Response `InResponseTo` | Equals the request's `ID` |
| Assertion `Version`, `Issuer` | `2.0`, and the provider's entity identifier, ordinally |
| `SubjectConfirmation` | One whose method is `bearer` meets the next four rows; others are ignored |
| Its `Recipient` | Equals the callback address |
| Its `InResponseTo` | Equals the request's `ID`; its absence refuses |
| Its `NotOnOrAfter` | Present, and not passed |
| Its `NotBefore` | Absent, as the profile requires |
| Conditions `NotBefore`, `NotOnOrAfter` | Not before, and not passed, when present |
| `AudienceRestriction` | At least one, and each one lists the connection's entity identifier |
| `OneTimeUse` | Accepted: an assertion is used once in any case |
| `ProxyRestriction` | Refused: it limits who may issue statements of their own from the assertion, which is what this server does |
| Any other condition | Refused, as SAML 2.0 Core §2.5.1.1 requires of one that is not understood |
| `AuthnStatement` | Exactly one, whose `AuthnInstant` is not in the future |
| Its `SessionNotOnOrAfter` | Not passed, when present |

- Addresses and identifiers are compared ordinally, and the callback address is the one built from the tenant's stored
  issuer, never the request's.
- Times are judged with the tenant's effective `clock_skew`. A time is a UTC `xs:dateTime`, written with `Z` or with no
  zone; one with an offset is refused, as SAML 2.0 Core §1.3.3 allows none.
- When the parked request has `prompt=login`, an `AuthnInstant` earlier than the request refuses the sign-in, since some
  providers ignore `ForceAuthn`. `max_age` alone is judged by the age of `AuthnInstant`, as
  [ADR-1562](1562-a-redirect-connection-signs-a-user-in-through-a-single-use-transaction-bound-to-the-browser.md) says,
  so an authentication within that age passes, also when it is earlier than the request.
- A `SubjectConfirmationData` `Address` is not compared: a browser that changes networks between two requests is
  ordinary.

### 4. An assertion counts once

The transaction spends a response, since the `ID` it answers was minted for that transaction. SAML 2.0 Profiles §4.1.4.5
also asks for a record of the assertions that were used, so the assertion's `ID` is recorded with the provider's entity
identifier in NCode.Jose's `IReplayCache`, under the tenant's partition, after every other check and before the
principal is built. The entry lasts until the bearer `NotOnOrAfter` plus the clock skew, and at most an hour: by then no
transaction is left that the assertion could answer. The SAML bearer grant writes the same entry
([ADR-1576](1576-a-saml-assertion-is-a-presented-token-that-the-saml-bearer-grant-spends-once.md)), so no assertion is
spent on two paths.

### 5. The subject

The connection's option `name_id_format` holds one format identifier. It is
`urn:oasis:names:tc:SAML:2.0:nameid-format:persistent` by default.

- The assertion's `NameID` has that format; a `NameID` without a `Format` has `unspecified`. Another format refuses the
  sign-in, and the server logs the one it saw.
- Its value, unchanged and at most 256 characters, is the subject. A `NameQualifier`, when present, equals the
  provider's entity identifier, and an `SPNameQualifier`, when present, the connection's, or the sign-in is refused,
  because the value then belongs to another pair of parties. A presented token's qualifiers are judged as
  [ADR-1576](1576-a-saml-assertion-is-a-presented-token-that-the-saml-bearer-grant-spends-once.md) section 2 says.
- `transient` is refused as an option: a user would get a new principal at each sign-in. A `BaseID` and an `EncryptedID`
  are refused.
- An operator who names another format, such as `emailAddress` or `unspecified`, states that the provider never gives a
  value to a second person. The option and the console say so.
- A write that changes `name_id_format` is refused with `409` while the connection has a federated identity, as a change
  of the provider is
  ([ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md)
  section 2).

### 6. The claims

The strategy returns an `UpstreamIdentity`
([ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md)): the
subject, the provider's entity identifier as the issuer, `AuthnInstant` as the authentication time,
`SessionNotOnOrAfter` as the end of the session, the methods, the attributes and the mapping.

- An upstream claim's type is an `Attribute`'s `Name`, and its values are the text of each `AttributeValue`. An
  attribute that repeats adds its values. A value with an element inside and an `EncryptedAttribute` refuse the sign-in,
  and `NameFormat`, `FriendlyName` and `xsi:type` are ignored.
- The `NameID` is the subject and no claim. An operator who wants the email sends it as an attribute.
- SAML itself says nothing about an email's verification, so `email` counts as verified only under
  `trust_unmarked_email` and the trusted domains. An attribute named `email_verified` is the one exception: it is judged
  as [ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md) section
  6 judges that claim, trusted domains included. As that section says, it speaks for the upstream `email` claim alone,
  so it says nothing, `true` or `false`, about an address read from an attribute of another name, such as each one the
  default mapping reads.
- Without `claims`, the default mapping reads the names that Entra ID and AD FS send and the LDAP names that other
  providers send:

| Claim | Read from, in this order |
| --- | --- |
| `name` | `http://schemas.microsoft.com/identity/claims/displayname`, `urn:oid:2.16.840.1.113730.3.1.241`, `displayName` |
| `given_name` | `http://schemas.xmlsoap.org/ws/2005/05/identity/claims/givenname`, `urn:oid:2.5.4.42`, `givenName` |
| `family_name` | `http://schemas.xmlsoap.org/ws/2005/05/identity/claims/surname`, `urn:oid:2.5.4.4`, `sn` |
| `preferred_username` | `http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name`, `http://schemas.xmlsoap.org/ws/2005/05/identity/claims/upn`, `urn:oid:0.9.2342.19200300.100.1.1`, `uid` |
| `email` | `http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress`, `urn:oid:0.9.2342.19200300.100.1.3`, `mail` |

- The methods come from `AuthnContextClassRef` and from the values of the attribute
  `http://schemas.microsoft.com/claims/authnmethodsreferences`, through registered data that names an RFC 8176 value for
  each known one: `pwd` for the SAML classes `Password` and `PasswordProtectedTransport`, `otp` for `TimeSyncToken`, and
  `mfa` for `MobileTwoFactorContract`, `http://schemas.microsoft.com/claims/multipleauthn` and
  `https://refeds.org/profile/mfa`. A value that is not registered gives no method. They reach `amr` and `acr` only
  where the connection's mapping trusts them.

### 7. Failures

A refusal is a reason of the strategy's own vocabulary, which the server logs with the tenant and the connection. The
user sees `connection_failed`. No text of a response, such as a provider's `StatusMessage`, reaches a page or an audit
record, and none reaches a log, except the name identifier format that section 5 logs.

## Options considered

For an unsolicited response:

- **Accepting it as an option of a connection.** Rejected: it has no request, so neither the browser nor `InResponseTo`
  binds it, and the replay record would be the only defense. The user's own provider session makes the solicited path a
  redirect without a prompt.
- **Taking it as a hint: discarding it and starting a solicited sign-in.** Rejected: the post would begin a sign-in on
  another site's word, which ends in the login forgery it was meant to avoid, and a tile that names the client's address
  needs none of it.

For the signature:

- **Requiring the assertion's own signature.** Rejected: errata E93 accepts either one over HTTP-POST, a signature over
  the response covers the assertion inside, and Entra ID and Google each have a setting that signs the response.
- **Requiring both.** Rejected: neither is the default of the providers above, and the second adds nothing once every
  value is read from verified octets.

For several assertions:

- **Accepting more than one and reading the first that is valid,** as errata E26 allows a provider to send. Rejected:
  which one is read would depend on the order an attacker can influence, and the providers send one.

For the subject:

- **Accepting whatever format arrives.** Rejected: one connection would key a user by an email address one day and by an
  opaque value the next, and the two key spaces could collide.
- **`persistent` alone.** Rejected: Google Workspace sends the email address unless a company stores another attribute,
  so the option is the operator's to take knowingly.
- **An attribute as the subject, such as Entra ID's object identifier, or the `pairwise-id` and `subject-id` of the SAML
  subject identifier profile.** Rejected:
  [ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md) gives no
  option that selects another claim, and each of these providers can send the same value as the `NameID`. `subject-id`
  also needs its scope checked against a metadata extension that enterprise providers don't publish.

For reuse:

- **The transaction alone.** Rejected: it holds for this path, but the profile asks for the record in words, and the
  record also covers the bearer grant.

Chosen: one solicited response, one signed assertion, one format.

## Consequences

- A tile that posts an unsolicited response fails with `sign_in_expired`. The guide for each provider shows the address
  to give the tile.
- A provider at its defaults signs users in when it sends a persistent identifier. For Google Workspace the operator
  sets the format to `emailAddress` and decides that addresses are not reused. AD FS sends a `NameID` only where a claim
  rule issues one, so its operator adds the rule.
- An operator who picks `emailAddress` and later gives a leaver's address to a new person hands over the account.
- A provider whose clock is off by more than the skew fails every sign-in, with the reason in the log.
- A smell that this is wrong: a second format in one connection, a check that is skipped because the response came from
  a known provider, or an option that turns a row of section 3 off.

## References

- [ADR-1562](1562-a-redirect-connection-signs-a-user-in-through-a-single-use-transaction-bound-to-the-browser.md): A
  redirect connection signs a user in through a single-use transaction bound to the browser
- [ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md): A
  connection maps only listed claims and vouches for emails only in its trusted domains
- [ADR-1573](1573-the-saml-strategy-reads-only-the-octets-a-verified-signature-covers.md): The SAML strategy reads only
  the octets a verified signature covers
- [ADR-1575](1575-a-saml-connection-trusts-its-providers-metadata-and-publishes-its-own.md): A SAML connection trusts
  its provider's metadata and publishes its own
- [ADR-1576](1576-a-saml-assertion-is-a-presented-token-that-the-saml-bearer-grant-spends-once.md): A SAML assertion is
  a presented token that the SAML bearer grant spends once
- [SAML 2.0 Profiles](https://docs.oasis-open.org/security/saml/v2.0/saml-profiles-2.0-os.pdf) §4.1.4 and §4.1.5,
  [SAML 2.0 Core](https://docs.oasis-open.org/security/saml/v2.0/saml-core-2.0-os.pdf) §1.3.3, §2.5.1 and §8.3,
  [SAML 2.0 Bindings](https://docs.oasis-open.org/security/saml/v2.0/saml-bindings-2.0-os.pdf) §3.4 and §3.5, and the
  [approved errata](https://docs.oasis-open.org/security/saml/v2.0/sstc-saml-approved-errata-2.0.pdf) E26, E92 and E93.
- [Entra ID: single sign-on SAML protocol](https://learn.microsoft.com/en-us/entra/identity-platform/single-sign-on-saml-protocol)
  and
  [certificate signing options](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/certificate-signing-options).
- [Google Workspace: set up your own custom SAML app](https://knowledge.workspace.google.com/admin/apps/set-up-your-own-custom-saml-app).
- [RFC 8176](https://www.rfc-editor.org/rfc/rfc8176): the values of `amr`.
