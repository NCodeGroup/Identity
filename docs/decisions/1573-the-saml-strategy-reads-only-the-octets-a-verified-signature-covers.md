# 1573. The SAML strategy reads only the octets a verified signature covers

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

The `saml` strategy ([ADR-1572](1572-a-tenant-federates-over-openid-connect-or-saml-and-not-over-ws-federation.md))
decides who a user is from an XML document that the user's browser delivers. The document carries its own signature,
which names the part it covers by an identifier, transforms that part and signs a digest of the result. .NET has no SAML
2.0 service provider, so the strategy either takes a library or is written here.

The forces:

- **Signature wrapping.** A checker that answers "the signature is valid" and a reader that then looks for the assertion
  can find two different elements. Research on 14 SAML frameworks found 11 open to it (Somorovsky and others, USENIX
  Security 2012), and it still recurs: ITfoxtec.Identity.Saml2 fixed it in November 2026, where the reader searched the
  whole document for an assertion.
- **One document, two readings.** A comment inside a name identifier, a second parser, or a canonicalization that fails
  and yields nothing has each let an attacker change what is read without changing what is signed.
- **XML is expensive to refuse.** Document type declarations, entity expansion, deep nesting and long attribute lists
  cost memory and time before any signature is checked. `System.Security.Cryptography.Xml` had twelve advisories in
  2026: eight in its XML encryption, one in how it reads a `KeyInfo` certificate, and three denials of service in
  processing signed XML.
- **The keys are the family's.** A connection's key pairs are stored secrets that come from
  `IConnectionCredentialProvider` as NCode.Secrets keys
  ([ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md)). The
  signatures of the family's protocols go through the algorithms of NCode.Jose, and a second key and algorithm policy is
  what
  [ADR-1285](1285-the-protocol-client-is-a-framework-free-library-over-the-familys-jose-stack-and-named-key-rings.md)
  refuses for the protocol client.
- **What a dependency brings.** A shipping package passes its dependencies to every consumer. They must stay on the
  target framework's release band
  ([ADR-1519](1519-every-microsoft-extensions-aspnet-core-and-ef-core-package-is-on-the-target-frameworks-release-band.md)),
  must not replace the consumer's logging generator
  ([ADR-1385](1385-no-shipping-package-replaces-its-consumers-logging-generator-or-carries-microsoft-extensions-http-resilience.md)),
  and their fixes wait out the cooldown of
  [project-template ADR-0009](project-template/0009-new-dependency-versions-wait-a-cooldown.md) or need a dated
  exception.

The decision is right if no code that reads a user's identity can reach an octet that no trusted key signed, and if that
holds by the shape of the code and not by a check somebody can forget.

## Decision

**The family implements the SAML 2.0 service provider itself, in `NCode.Identity.OpenId.Connections.Saml`. A verified
signature yields the canonical octets it covers, those octets are parsed again as a document of their own, and every
value the strategy returns comes from that document. Canonicalization is the one thing taken from
`System.Security.Cryptography.Xml`; signatures and key unwrapping are NCode.Jose's, over NCode.Secrets keys.**

### 1. One strict reader

Every document from outside, a response, a presented assertion, a decrypted assertion, verified octets or a provider's
metadata, is parsed by one reader:

- The bytes become text through the strict UTF-8 of
  [ADR-1266](1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md),
  and the reader is given that text, so an XML declaration chooses no encoding. A declaration that names another
  encoding is refused. A leading byte order mark is skipped, because published metadata, such as Entra ID's, starts with
  one.
- A document type declaration is refused, so no entity but XML's five and character references exists, and nothing is
  resolved. A processing instruction is refused.
- The document is bounded before it is parsed and while it is: 256 KiB of octets, 32 levels of nesting, 4,096 elements,
  and 64 attributes and namespace declarations on one element. The size is a host option of at most 1 MiB, validated at
  startup; the others are fixed. A provider's metadata has the size bound of
  [ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md)
  instead.
- White space is kept, and element and attribute names are compared by namespace and local name.

### 2. What a signature may look like

SAML 2.0 Core §5.4 profiles XML Signature narrowly, and the strategy accepts that profile alone. The signature is a
direct child of the element it signs, a `Response` or an `Assertion`, and each has at most one.

| Part | Accepted |
| --- | --- |
| `Reference` | Exactly one, whose `URI` is `#` and the `ID` of the parent element |
| `Transform` | Enveloped signature, then exclusive canonicalization without comments, each once, in that order |
| `CanonicalizationMethod` | Exclusive canonicalization without comments |
| `InclusiveNamespaces` | A `PrefixList` on either canonicalization |
| `DigestMethod` | SHA-256, SHA-384, SHA-512 |
| `SignatureMethod` | RSA PKCS #1 v1.5 and RSA-PSS without parameters, each with SHA-256, SHA-384 or SHA-512; ECDSA with SHA-256 on P-256, SHA-384 on P-384 and SHA-512 on P-521 (RFC 9231 §2.3) |
| `KeyInfo` | Ignored: a key comes from the connection's trust alone ([ADR-1575](1575-a-saml-connection-trusts-its-providers-metadata-and-publishes-its-own.md)) |
| `Object` and every other child | Refused, as the approved errata's E91 advises |

SHA-1, MD5, DSA and HMAC are not accepted, and no setting accepts them. An RSA key is at least 2048 bits. The accepted
signature and digest identifiers are registered data that names a NCode.Jose algorithm or a hash
([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)), so an algorithm NCode.Jose gains is one
registration.

### 3. From a signature to a document

Verification is one operation. It takes an element and the trusted keys, and returns a parsed document or a refusal,
never `true`:

1. The shape of section 2 is checked on the signature that is the element's own child. The reference is compared with
   the parent's `ID` and never resolved, so a second element with the same `ID` is never looked for.
2. `SignedInfo` is canonicalized and its signature verified with `SignatureAlgorithm.Verify` under each trusted key the
   algorithm fits, at most 16. The verified octets are parsed by the reader of section 1, and step 3 reads the
   reference, its transforms and its digest from that document, never from the received `SignedInfo`, where a comment
   can split a `DigestValue`.
3. The signature is taken out, the element is canonicalized in its place in the document, so the namespaces a
   `PrefixList` names are found, and the digest of those octets is compared with that reference's in fixed time.
4. The element's octets are parsed by the reader of section 1, and the result is the only form of the element handed on.
   A canonicalization that fails, or yields nothing, is a refusal.

`XmlDsigExcC14NTransform` does the canonicalization. `SignedXml` and `EncryptedXml`, which find elements by identifier,
follow references and choose algorithms from the document, are banned in the package by `RS0030`.

Canonicalization drops comments, so a comment that splits a value is gone before the value is read. What the reader sees
is what the provider signed, whatever else the browser sent.

### 4. From a response to an assertion

The steps run in order, and every value is read from octets that a step verified:

1. When the `Response` has a signature, it is verified, and the document of its octets replaces the response.
2. The response holds exactly one `Assertion` or `EncryptedAssertion` as a direct child. None, or more than one, is
   refused.
3. An `EncryptedAssertion` is decrypted, as section 5 says, and its plaintext parsed by the reader.
4. When the `Assertion` has a signature, it is verified where the provider signed it, on the assertion element of the
   received response or of the decrypted plaintext, and the document of its octets replaces the assertion. The copy in
   the response's canonical octets is not verified: exclusive canonicalization drops a namespace declaration that no
   name uses, such as one for `xs` that only an `xsi:type` value needs and a `PrefixList` names, so the digest would not
   match. The response's signature covers that same element, its only assertion.
5. The assertion is accepted only when step 1 or step 4 verified a signature. A signature that is present and does not
   verify refuses the whole, also when the other one verified.

When only the assertion is signed, the `Response` around it is a browser's word: its status, issuer, destination and
`InResponseTo` can refuse a sign-in and supply no value.

### 5. Encrypted assertions

An assertion is decrypted with a key pair of the connection whose `use` is `enc`, and every key in its validity window
is tried. A provider that encrypts nothing is accepted too: encryption keeps claims from the browser, and the signature
is what makes them true.

| Part | Accepted |
| --- | --- |
| Key transport | RSA-OAEP with one hash for the digest and the mask: SHA-1 (`rsa-oaep-mgf1p`), SHA-256, SHA-384 or SHA-512 |
| Content, always | AES-128, AES-192 and AES-256 in GCM |
| Content, inside a verified signed `Response` | AES-128, AES-192 and AES-256 in CBC |

- RSA PKCS #1 v1.5 key transport, key agreement, Triple DES and a `CipherReference` are refused.
- CBC gives an attacker who can submit ciphertexts a padding oracle. The errata's E93 asks a relying party to require
  integrity protection before it decrypts CBC, and a verified signature over the enclosing response is that protection.
  A provider that encrypts with CBC is set to sign the response as well as the assertion, an option that Entra ID and AD
  FS both have.
- The content key is unwrapped with NCode.Jose's RSA-OAEP, the plaintext lives in a sensitive rental, and every failure
  of a key, a tag or a padding is one refusal with one reason.

### 6. The seams

- `ISamlAssertionReader`, registered with `TryAddSingleton`, is sections 1 to 5: it takes the octets, the trusted keys
  and the decryption keys, and returns a `SamlAssertion`, a plain record with no XML type in it, or a refusal. For a
  response, the record also carries the response's status, issuer, destination and `InResponseTo`, and which of the two
  was signed. A deployment that must run a certified library replaces this one service.
- The checks of the profile
  ([ADR-1574](1574-a-saml-sign-in-takes-one-solicited-signed-assertion-and-one-name-identifier-format.md)) are pure
  functions over `SamlAssertion`, tested without XML and without a server.

## Options considered

The three libraries were read at their newest release of December 2026.

| | Sustainsys.Saml2 | ITfoxtec.Identity.Saml2 | Microsoft.IdentityModel.Tokens.Saml | In the family |
| --- | --- | --- | --- | --- |
| License | MIT | BSD-3-Clause | MIT | Apache-2.0 |
| Maintenance | Version 2 takes security and critical fixes; version 3 moves dynamic configuration, custom validation and encryption to a paid tier | One vendor, for its own identity platform | Microsoft, with the .NET identity stack | The family |
| Covers Web Browser SSO | Yes | Yes | No: tokens alone, no request, response or metadata | What the family needs |
| Encrypted assertions | Yes | Yes | No | Yes |
| Wrapping | Checks the reference and the transforms, then reads the same tree | The same, and fixed a wrapping flaw in November 2026 | Verifies while it reads, over an assertion alone | Reads the verified octets |
| Entity expansion | No resolver, a depth limit | DTD prohibited | Bounded reader | DTD prohibited, bounded |
| Keys | `X509Certificate2` | `X509Certificate2` | `SecurityKey`, a second key model | NCode.Secrets |
| Brings to a consumer | Three Microsoft.IdentityModel packages, `System.Configuration.ConfigurationManager` and `System.Security.Cryptography.Xml` | Microsoft.IdentityModel, `System.ServiceModel.Primitives` and `System.Security.Cryptography.Xml` | Microsoft.IdentityModel | `System.Security.Cryptography.Xml` |

- **Sustainsys.Saml2 behind a seam.** Rejected: a connection is configured at run time in a tenant's data, which is the
  dynamic configuration version 3 puts in its paid tier, and the version it develops for everyone's use takes fixes
  alone.
- **ITfoxtec.Identity.Saml2 behind a seam.** Rejected, though it is the best kept of the three: it verifies a tree and
  then reads that tree, so its safety rests on each query being right. Three of its releases between November and
  December 2026 fixed how it chose the element or the field it read.
- **The Microsoft.IdentityModel SAML handlers, with the protocol written here.** Rejected: the family would write the
  bindings, the response, the metadata and the decryption, which is most of the work, and take a second JOSE and key
  stack for the rest.
- **A native implementation over `SignedXml` and `EncryptedXml`.** Rejected: `SignedXml` answers whether a signature is
  valid and not what it covers, which is the shape that wrapping exploits, and `EncryptedXml` is where eight of the
  twelve advisories of 2026 lie.
- **A canonicalizer of the family's own.** Rejected: exclusive canonicalization is a precise algorithm with subtle
  namespace rules, the platform's is serviced with .NET, and a defect in it can refuse a good signature but not admit
  unsigned text, because what it returned is both what the digest covers and what is read.
- **A sidecar or a gateway that turns SAML into OpenID Connect.** Rejected: a self-hoster would run a second identity
  server to configure a connection of this one.

Chosen: a native reader that hands on nothing but verified octets. The part that must be right is small, it is written
once, and a wrapped assertion has no path to it. A library behind a seam would leave the family answering for code it
cannot shape, on the path that decides who a user is.

## Consequences

- The family owns a security-critical parser. It owes it the attacks that broke others, as tests: the eight wrapping
  forms of the 2012 paper on the response and on the assertion, both signed with a `PrefixList` that names a prefix the
  response declares, a duplicated `ID`, a comment inside each value and inside a `DigestValue`, an `Object`, a foreign
  transform, a canonicalization that yields nothing, a document type declaration, each bound of the reader, SHA-1, and a
  CBC ciphertext outside a signed response.
- Fixtures signed by the family's own code prove little, so the fixtures come from other implementations: recorded
  responses of each provider the documentation names, and an end-to-end suite that signs in through a provider in a
  container.
- A provider that signs with SHA-1, or canonicalizes inclusively, fails the sign-in with a logged reason, and its
  administrator changes a setting there.
- Every assertion is parsed two or three times. A response is a few kilobytes, read once per sign-in.
- An advisory for `System.Security.Cryptography.Xml` touches the family only where it concerns canonicalization, and the
  bounds of section 1 apply before that code runs.
- Smells that this is wrong: a method that returns whether a signature is valid, an `XmlDocument` that crosses a type's
  public surface, or a lookup by `ID`.

## References

- [ADR-1572](1572-a-tenant-federates-over-openid-connect-or-saml-and-not-over-ws-federation.md): A tenant federates over
  OpenID Connect or SAML and not over WS-Federation
- [ADR-1563](1563-a-connection-owns-its-upstream-credentials-as-secrets-and-fetches-provider-documents-on-use.md): A
  connection owns its upstream credentials as secrets and fetches provider documents on use
- [ADR-1266](1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md):
  Binary data uses BufferFactory rentals with explicit sensitivity, and text only strict encodings
- [ADR-1285](1285-the-protocol-client-is-a-framework-free-library-over-the-familys-jose-stack-and-named-key-rings.md):
  The protocol client is a framework-free library over the family's JOSE stack and named key rings
- [ADR-1385](1385-no-shipping-package-replaces-its-consumers-logging-generator-or-carries-microsoft-extensions-http-resilience.md):
  No shipping package replaces its consumers' logging generator or carries Microsoft.Extensions.Http.Resilience
- [ADR-1519](1519-every-microsoft-extensions-aspnet-core-and-ef-core-package-is-on-the-target-frameworks-release-band.md):
  Every Microsoft.Extensions, ASP.NET Core and EF Core package is on the target framework's release band
- [SAML 2.0 Core](https://docs.oasis-open.org/security/saml/v2.0/saml-core-2.0-os.pdf) §5.4 and §6, and the
  [approved errata](https://docs.oasis-open.org/security/saml/v2.0/sstc-saml-approved-errata-2.0.pdf) E91 and E93.
- [RFC 9231](https://www.rfc-editor.org/rfc/rfc9231) §2.3: the XML Signature algorithm identifiers.
- [On Breaking SAML: Be Whoever You Want to Be](https://www.usenix.org/conference/usenixsecurity12/breaking-saml-be-whoever-you-want-be):
  signature wrapping, and the "see what is signed" countermeasure.
- [The Fragile Lock](https://portswigger.net/research/the-fragile-lock): two parsers over one document, and
  canonicalization that fails open.
- [Sustainsys.Saml2](https://github.com/Sustainsys/Saml2/tree/v2.12.0) 2.12.0 and the
  [plan for version 3](https://github.com/Sustainsys/Saml2/blob/main/README.md),
  [ITfoxtec.Identity.Saml2](https://github.com/ITfoxtec/ITfoxtec.Identity.Saml2/tree/4.24.0) 4.24.0, and
  [Microsoft.IdentityModel.Tokens.Saml](https://www.nuget.org/packages/Microsoft.IdentityModel.Tokens.Saml/8.26.0)
  8.26.0, each read on 2026-12-31.
