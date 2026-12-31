# 1575. A SAML connection trusts its provider's metadata and publishes its own

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

A SAML connection is a pair of parties that know each other's entity identifier, addresses and keys. SAML 2.0 Metadata
is the document each publishes for the other: the provider's names its sign-on address and signing certificates, and the
service provider's names its callback address and the certificates it signs and decrypts with.
[ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md) decides
how a connection holds its own keys and fetches a provider's documents.

The forces:

- **Certificates expire on both sides.** A provider replaces its signing certificate every few years, and sign-ins stop
  on that day for a service that learned the old one by hand. The same holds the other way round.
- **Not every provider has a metadata address.** Entra ID and AD FS publish one. Google Workspace gives the
  administrator a file to download, or the values to copy.
- **What makes metadata true.** A signature inside a metadata document is made with a key that has to be known
  beforehand. For a document fetched from the provider's own `https` address, the address is what the operator trusts,
  and the signing key it names is the one the signature uses.
- **A certificate here is a wrapper around a key.** The OASIS metadata interoperability profile tells a consumer to take
  the key and to judge nothing else in the certificate, neither its dates nor its issuer. A certificate that no
  authority issued says nothing that the metadata around it does not.
- **Providers ask for certificates, not keys.** Entra ID and AD FS take a service provider's key as an X.509
  certificate, and a key pair the server generates has none.
- **A connection exists before the provider knows it.** The operator registers this server at the provider first, from
  an address or a document.

The decision is right if a provider that rolls its certificate over in its metadata interrupts nobody, if an operator
can register a connection at every provider the family documents, and if no certificate is ever trusted because of what
it says about itself.

## Decision

**A connection names its provider by entity identifier and takes the sign-on address and the signing keys either from
the provider's metadata address, fetched on use, or from values the operator writes. It publishes its own metadata at an
address of its own, which is also its entity identifier, with a self-signed certificate for each of its keys.**

### 1. The options

```json
{
  "entity_id": "https://idp.partner.example/saml",
  "metadata_url": "https://idp.partner.example/saml/metadata",
  "name_id_format": "urn:oasis:names:tc:SAML:2.0:nameid-format:persistent"
}
```

| Member | Meaning |
| --- | --- |
| `entity_id` | The provider's entity identifier, required, at most 1024 characters, compared ordinally |
| `metadata_url` | The `https` address of the provider's metadata |
| `single_sign_on_url`, `signing_certificates` | Instead of `metadata_url`: the provider's HTTP-Redirect sign-on address, `https`, and 1 to 10 certificates in PEM or base64 DER |
| `name_id_format` | [ADR-1574](1574-a-saml-sign-in-takes-one-solicited-signed-assertion-and-one-name-identifier-format.md) section 5 |
| `claim_mapping` | [ADR-1564](1564-a-connection-maps-only-listed-claims-and-vouches-for-emails-only-in-its-trusted-domains.md) section 2 |
| `presented_tokens` | [ADR-1565](1565-an-upstream-token-selects-its-connection-by-issuer-and-counts-only-for-opted-in-uses.md) section 1, read as [ADR-1576](1576-a-saml-assertion-is-a-presented-token-that-the-saml-bearer-grant-spends-once.md) says |

- The object is closed, and holds either `metadata_url` or the two members that stand for it. A write checks the shape,
  imports each certificate's key under the rules of
  [ADR-1573](1573-the-saml-strategy-reads-only-the-octets-a-verified-signature-covers.md) section 2, and makes no
  outbound call.
- The API takes no metadata document. The management console reads a provider's file in the browser and fills in the
  members, so one form of the data is stored and shown.
- A certificate in `signing_certificates` is public, so it is an option and not a secret. An operator adds a provider's
  next certificate beside the present one ahead of a rollover, and removes the old one after it.
- `entity_id` is the provider's identity: a write that changes it is refused with `409` while the connection has a
  federated identity
  ([ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md)
  section 2).
- `CredentialOptions` are `entity_id`, `metadata_url`, `single_sign_on_url` and `signing_certificates`, so a promotion
  keeps the target's provider
  ([ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md)
  section 5).

### 2. Reading a provider's metadata

The document is fetched when a sign-in or an assertion first needs it, over the `upstream` transport and within every
bound of [ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md)
section 6: refreshed after 15 minutes, served for an hour at most, 512 KiB at most, shared between callers and tenants
by its address. It is parsed by the strict reader of
[ADR-1573](1573-the-saml-strategy-reads-only-the-octets-a-verified-signature-covers.md).

- The root is one `EntityDescriptor` whose `entityID` equals the connection's `entity_id`. An `EntitiesDescriptor`,
  which lists the members of a federation, is refused.
- It has one `IDPSSODescriptor` for the SAML 2.0 protocol, with a `SingleSignOnService` for HTTP-Redirect at an `https`
  address. Other roles, such as the WS-Federation one AD FS and Entra ID publish in the same document, are ignored.
- The signing keys are those of every `KeyDescriptor` whose `use` is `signing` or absent, at most 16: the key of its
  `X509Certificate` or its `KeyValue`. A descriptor with more than one certificate, or with a `KeyValue` that differs
  from its certificate's key, refuses the document: the interoperability profile permits neither, and a certificate's
  issuing chain would otherwise add keys that can sign assertions.
- A `validUntil` that has passed refuses the document. A `cacheDuration` never lengthens the bounds above.
- A signature on the document is not evaluated. The trust is the operator's `https` address, and nothing in the document
  can add to it.

### 3. Which keys are trusted

- Every signing key of the metadata, or of `signing_certificates`, is trusted alike, so both certificates of a rollover
  verify. Of a certificate only the key is used: its dates, its issuer, its extensions and its revocation are not
  judged, as the interoperability profile requires. What ends the trust in a key is its absence from the metadata or the
  options.
- A signature that no key verifies, the response's or the assertion's, causes a refresh, at most once in 5 minutes for
  one address, as an unknown `kid` does for a key set, and is judged again once.
- A provider that publishes its next certificate ahead of time therefore interrupts nobody, one that swaps it at once
  interrupts sign-ins for 5 minutes at most, and a key it withdraws is trusted for an hour at most.

### 4. The connection's own metadata

`GET {tenant route}/account/connections/{name}/metadata` answers the service provider metadata of a `saml` connection,
as `application/samlmetadata+xml`. The package of the strategy maps it.

- The address, built from the tenant's stored issuer, is the connection's entity identifier too, so an operator who has
  the connection's name knows both, and the callback address, before the connection exists. Each connection is a service
  provider of its own: two connections to one provider are two applications there.
- It answers for an enabled and for a disabled connection, because the registration at the provider comes first, and
  `404` for a name with no `saml` connection. It needs no authentication, counts on the `openid` rate-limit surface
  ([ADR-1246](1246-rate-limits-are-registered-descriptors-counted-in-shared-coordination-counters.md)) and may be cached
  for an hour.
- It holds one `SPSSODescriptor` with the callback address over HTTP-POST, the connection's `NameIDFormat`,
  `WantAssertionsSigned` as `true`, `AuthnRequestsSigned` when the connection has an active signing key, a
  `cacheDuration` of an hour, and no signature. `WantAssertionsSigned` asks a provider to sign the assertion itself; a
  signed response is accepted too
  ([ADR-1574](1574-a-saml-sign-in-takes-one-solicited-signed-assertion-and-one-name-identifier-format.md) section 3).
- It names every signing certificate in its validity window, so a provider learns the next one before it signs, and the
  encryption certificate of one key alone, the one in its active window that activated last, so a provider encrypts to
  the current one while the earlier ones still decrypt
  ([ADR-1403](1403-a-stored-secret-has-an-active-window-inside-its-validity-window-honored-on-every-use.md)).
- It has no `SingleLogoutService`: single logout is not part of the strategy
  ([ADR-1572](1572-a-tenant-federates-over-openid-connect-or-saml-and-not-over-ws-federation.md)).

### 5. The connection's keys and their certificates

A connection of the `saml` strategy holds key pairs the server generates, as
[ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md) says:
`use` `sig` with an RSA key of 2048 bits or more or an EC key, and `use` `enc` with an RSA key. A shared secret is
refused with `409`, because the strategy presents none. A connection needs no key at all when its provider asks for no
signed request and encrypts nothing.

- The server issues a self-signed X.509 certificate when it generates the key pair, while it holds the private key:
  SHA-256, the subject `CN=` and the first 64 characters of the connection's name, the most RFC 5280 allows a common
  name, a random serial number, and the secret's own validity.
- The certificate is public and is stored beside the public key
  ([ADR-1268](1268-an-asymmetric-secrets-public-key-is-stored-beside-it-and-read-without-its-private-key.md)), so the
  metadata is written without a read of private material, and the same certificate is answered every time. The
  public-key route answers it too, for a provider that takes a file.
- An `expiresWhen` can be brought forward and is refused past the certificate's end: a key that must live longer is
  rotated, because a provider holds the certificate and not the date.
- A rotation is
  [ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md)
  section 3's. A signing replacement is published at once and signs from its `activatesWhen`, which the operator sets to
  a time by which the provider has read the metadata, or has been given the new certificate. An encryption replacement
  is published in the metadata from its `activatesWhen`, and the key it replaces decrypts for as long as its validity
  window lasts.

## Options considered

For the provider's keys:

- **Importing the metadata once, when the connection is written.** Rejected: the first rollover stops every sign-in of
  the tenant until somebody reads the document again.
- **A metadata address alone.** Rejected: Google Workspace has none.
- **Storing an uploaded metadata document.** Rejected: an opaque document in the options hides which address and which
  keys are trusted, and it still goes out of date.
- **Requiring signed metadata under a pinned key.** Rejected: enterprise providers sign theirs with the key the document
  announces, so a pinned key would break at the rollover it is meant to survive. A federation that signs an aggregate
  under a registrar's key is another trust model, which a strategy of its own could serve.
- **Judging a certificate's dates.** Rejected: the profile forbids it, and a provider whose certificate has lapsed goes
  on signing with it. The metadata says which keys count.

For this side:

- **One entity identifier for the tenant.** Rejected: a provider ties an entity identifier to one application, one
  callback address and one set of claims, and the mix-up defense of
  [ADR-1562](1562-a-redirect-connection-signs-a-user-in-through-a-single-use-transaction-bound-to-the-browser.md) rests
  on an address for each connection.
- **An entity identifier the operator writes.** Rejected: the address is unique by construction, and two connections
  that took the same value would each accept the other's assertions.
- **The tenant's signing keys and certificates.** Rejected: a tenant's keys sign tokens, so a provider's certificate
  schedule would drive the tenant's key rollover.
- **A bare key in the metadata, as `KeyValue`.** Rejected: Entra ID and AD FS take a certificate.
- **Signing the certificate each time the metadata is read.** Rejected: an anonymous request would unwrap a private key,
  and the document would change on every read under an EC key.
- **A certificate the operator imports with its private key.** Rejected: no private key enters the server
  ([ADR-1104](1104-caller-supplied-public-keys-are-imported-through-the-key-types-descriptor-and-stored-by-an-encoding-independent-of-the-key-type.md)).
- **Signing the metadata.** Rejected: its reader fetched it over `https` from the address the operator registered, and a
  signature under a key it announces adds nothing.

Chosen: the provider's own document, read when it is needed, and one published document for each connection.

## Consequences

- A connection with a metadata address follows its provider's rollover alone. One with written certificates stops at the
  provider's rollover unless its operator adds the next certificate first, and the console shows each certificate's end
  to say so.
- Whoever controls a provider's metadata address controls who signs in through that connection, as with an OpenID
  provider's discovery document.
- The first sign-in after a quiet hour waits for a fetch.
- The names of a tenant's `saml` connections can be guessed at their metadata addresses. A connection's name is no
  secret: requests carry it.
- A provider that keeps one certificate for this service, and does not read metadata, needs the operator at each
  rotation.
- A smell that this is wrong: a certificate check that reads a date, or a second place that lists a provider's keys.

## References

- [ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md): A
  connection owns its upstream credentials as secrets and fetches provider documents on use
- [ADR-1573](1573-the-saml-strategy-reads-only-the-octets-a-verified-signature-covers.md): The SAML strategy reads only
  the octets a verified signature covers
- [ADR-1574](1574-a-saml-sign-in-takes-one-solicited-signed-assertion-and-one-name-identifier-format.md): A SAML sign-in
  takes one solicited, signed assertion and one name identifier format
- [ADR-1268](1268-an-asymmetric-secrets-public-key-is-stored-beside-it-and-read-without-its-private-key.md): An
  asymmetric secret's public key is stored beside it and read without its private key
- [ADR-1403](1403-a-stored-secret-has-an-active-window-inside-its-validity-window-honored-on-every-use.md): A stored
  secret has an active window inside its validity window, honored on every use
- [SAML 2.0 Metadata](https://docs.oasis-open.org/security/saml/v2.0/saml-metadata-2.0-os.pdf) §2.3, §2.4 and §4.1, and
  the [Metadata Interoperability Profile](https://docs.oasis-open.org/security/saml/Post2.0/sstc-metadata-iop-os.pdf)
  §2.6.1.
- [Google Workspace: set up your own custom SAML app](https://knowledge.workspace.google.com/admin/apps/set-up-your-own-custom-saml-app):
  the metadata is a download.
- [Add-AdfsRelyingPartyTrust](https://learn.microsoft.com/en-us/powershell/module/adfs/add-adfsrelyingpartytrust): AD FS
  registers and updates a relying party from its metadata address.
