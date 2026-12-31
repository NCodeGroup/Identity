# 1568. A passkey is a second factor scoped to its tenant's issuer host

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

`passkey` is a second-factor kind of
[ADR-1566](1566-a-second-factor-is-a-registered-kind-that-a-sign-in-asks-for-through-one-seam.md): a WebAuthn credential
whose private key the end user's authenticator holds. It is the one kind that a phishing page can't relay, because the
browser binds the signature to the site's address. [Web Authentication Level 3](https://www.w3.org/TR/webauthn-3/), a
W3C Recommendation, defines the ceremonies and what the relying party verifies. Forces:

- **One host serves many tenants at different addresses.** Each tenant's address is its stored issuer
  ([ADR-1165](1165-a-tenants-stored-issuer-is-its-single-origin-and-its-mtls-alias-a-routed-second-host.md)). By default
  a credential works only at an origin whose host is its relying party ID (RP ID) or lies beneath it, and the RP ID
  can't be changed after registration.
- **A parent domain as the RP ID widens the trust.** WebAuthn §13.4.8 warns that code on any subdomain of the RP ID can
  exercise the credential, and on the hosted platform the sibling subdomains are other customers' tenants.
- **.NET has libraries, and each brings more than the task needs.** Fido2 (`fido2-net-lib`) and WebAuthn.Net are
  maintained and MIT-licensed. Both depend on Microsoft's IdentityModel tokens, a second JOSE stack beside the family's
  own, and on libsodium, a native library. The passkey support of ASP.NET Core Identity ships in the shared framework,
  but its documentation says that it isn't a general-purpose WebAuthn library, its handler is bound to
  `UserManager<TUser>`, and its options hold one RP ID for the host or leave it to the request's `Host` header.
- **Most of WebAuthn's difficulty is attestation:** its statement formats, certificate chains and metadata service.
  Without it, verification is the parsing of three small structures, a list of comparisons and one signature check, and
  WebAuthn §16 publishes test vectors for it.
- **Authenticators differ.** Some can't verify the user, some sync their keys between devices, many keep their signature
  counter at zero, and the browser's API needs script.

## Decision

**A passkey completes the second factor of a password sign-in. Its RP ID is the host of its tenant's issuer and its only
origin is the issuer's, the family verifies both ceremonies in a package pair of its own over the platform's
cryptography, attestation isn't asked for, and a signature counter that doesn't advance refuses the sign-in.**

1. **Verification is a capability of its own.** `NCode.Identity.WebAuthn.Abstractions` holds the contracts and
   `NCode.Identity.WebAuthn` the implementation, registered by `AddWebAuthnLibrary()`, which returns
   `IServiceBuilder<WebAuthnLibrary>`
   ([ADR-1500](1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md)).
   They create the options of both ceremonies and verify both responses, and know no tenant, account or OpenID type.
   `AddLocalAccountInteractiveAuthentication` takes that builder as it takes the mail library's, and the local-account
   kind supplies the relying party, the challenge and the credential.
   - `System.Formats.Cbor` reads the attestation object, NCode.Cose's `ICoseKeyConverter` reads the public key, and the
     platform's `ECDsa` and `RSA` check the signature.
   - The tests run WebAuthn §16's vectors for the registered algorithms through both ceremonies.
2. **Signature algorithms are registered, by COSE identifier.** `ES256` (-7), `ES384` (-35), `ES512` (-36) and `RS256`
   (-257, 2048 bits or more) are always there, and the first and the last are the two that WebAuthn itself assumes when
   a site lists none. `EdDSA` (-8, on Ed25519) joins them where the host registers the family's EdDSA support, as it
   does for tokens, and another algorithm, such as ML-DSA, joins by registering a strategy. The options list exactly
   what is registered, with `ES256` first, because an authenticator may pick any algorithm that is listed.
3. **The RP ID is the host of the tenant's issuer,** in the lowercase ASCII form that a browser gives it, and never
   comes from the request or a setting. The one accepted origin is the issuer's own, written as a browser serializes it
   (the scheme, that host, and the port unless it is the scheme's default) and compared as text, because a tenant's
   stored issuer can spell its host or port otherwise. A response made in a cross-origin frame (`crossOrigin` is `true`
   or `topOrigin` is present) is refused, because no page of the surface can be framed
   ([ADR-1256](1256-every-page-the-server-writes-has-a-strict-content-security-policy-and-is-framed-only-by-design.md)).
   A parent domain and WebAuthn's related origins aren't offered.
   - Tenants that share a host, as under the path strategy, share an RP ID and an origin. The server keeps them apart:
     it looks a credential up only among those of the account that is signing in, in its own tenant.
   - Each credential records its RP ID. One whose RP ID isn't the tenant's, because the issuer moved to another host,
     can't be used, doesn't count as held (ADR-1566 decision 7), and is listed as registered for another address.
   - The kind is unavailable while the issuer's host is an IP address, which is no valid RP ID.
4. **Attestation is `none`.** A statement that arrives anyway is neither verified nor stored, and the credential counts
   as one without attestation. NIST SP 800-63B-4 §4.1.3 says that missing attestation should not block authenticators
   for public-facing applications. The authenticator's model identifier (AAGUID) is kept as an unproven hint, to suggest
   a name and to find credentials of a model that an advisory names.
5. **User verification is `preferred` and recorded.** User presence is required in both ceremonies. The password is the
   other factor, so a security key without a PIN is accepted, and the user-verified flag changes neither `amr` nor
   `acr`.
6. **A discoverable credential is `preferred`.** The authenticator's own list then names the account, and a security key
   with no room for one still registers. Sign-in never depends on discovery: the password check has named the account,
   so the options list that account's credentials.
7. **A passkey is a second factor only.** It isn't offered in place of the password. The surface knows the connection,
   the account, its limits and its standing from the password check, and signing in with a passkey alone would be a
   second entry point with a discovery, a recovery and an enumeration model of its own. A backend without passwords
   registers its own `IInteractiveCredentialVerifier`
   ([ADR-1062](1062-the-op-serves-an-opt-in-interactive-sign-in-and-consent-surface-with-a-pluggable-credential-verifier.md)).
8. **A challenge is 32 random bytes, taken once.** It is a coordination record in the tenant's keyspace
   ([ADR-1554](1554-the-hosts-compose-ncode-coordination-through-one-package-that-binds-the-configured-provider-and-requires-each-needs-guarantees.md))
   that names the ceremony, the account, the RP ID and the session or pending sign-in it was made for, and a 256-bit
   handle names the record. The browser is given 5 minutes, WebAuthn §15.1's recommended timeout, and the record lives
   10, the upper end of its range. The server takes the record before it judges the response, so a response, right or
   wrong, spends it.
9. **The registration options** name the relying party (the tenant's `branding_display_name`, else the host), the end
   user and the credentials the account already has (`excludeCredentials`). The end user's `id` is the SHA-256 digest of
   the length-prefixed UTF-8 tenant, connection and account identifiers: opaque, the same for every passkey of the
   account, different between tenants that share a host, and unchanged by a tenant's move.
10. **A registration is stored once WebAuthn §7.1's checks pass:** the type `webauthn.create`, the challenge, the
    origin, the RP ID hash, user presence, the backup flags' consistency, a registered algorithm with a key that fits
    it, and a credential identifier of at most 1023 bytes that no account in the connection's store has in the tenant
    (ADR-1566 decision 5). An account holds at most ten passkeys.
11. **A sign-in is accepted once WebAuthn §7.2's checks pass:** the credential is one of the account's, a returned user
    handle is the account's, the type is `webauthn.get`, the challenge, the origin and the RP ID hash match, the user
    was present, the backup flags are consistent, the backup-eligible flag equals the stored one, the signature verifies
    under the stored key, and the counter advances.
12. **A counter that doesn't advance refuses the sign-in.** When the stored or the received counter isn't zero, the
    received one has to be greater. Otherwise the sign-in is refused, the stored counter stays, and
    `subject.second_factor` records the failure with the code `signature_counter_not_advanced`. The passkey stays
    enrolled: the signal can be a cloned key, a fault or two responses out of order, and a clone keeps raising it. Two
    zeros mean that the authenticator keeps no counter, and pass.
13. **What is kept.** The public key and the identifiers are public material and are stored unencrypted
    ([ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md)).

    | Data                                 | Written at                 | Use                                                            |
    | ------------------------------------ | -------------------------- | -------------------------------------------------------------- |
    | Credential identifier                | Registration               | Finds the credential                                           |
    | Public key, as the COSE_Key received | Registration               | Verifies a signature                                           |
    | RP ID                                | Registration               | Item 3                                                         |
    | Signature counter                    | Registration and every use | Item 12                                                        |
    | Transports                           | Registration               | Returned in the sign-in's options                              |
    | User-verified flag                   | Registration and every use | Recorded: whether the authenticator has ever verified the user |
    | Backup eligible                      | Registration               | Must stay the same                                             |
    | Backup state                         | Registration and every use | Shown to the end user: synced or on one device                 |
    | AAGUID                               | Registration               | Item 4                                                         |

    The name, the instants and the identifier the server mints are the credential's own (ADR-1566 decision 5).
14. **A passkey needs script.** The no-JavaScript forms of the security page, the challenge page and the enrollment page
    of a sign-in say so and offer the other kinds. After a removal the bundle tells the browser which credentials remain
    (`PublicKeyCredential.signalAllAcceptedCredentials`), where the browser has that method, so a password manager stops
    offering the one removed.
15. **No header is needed.** WebAuthn's two policy-controlled features, `publickey-credentials-create` and
    `publickey-credentials-get`, default to the page's own origin.

## Options considered

- **Fido2 or WebAuthn.Net.** Rejected: attestation isn't asked for, which leaves the family the smaller part of either
  library, and each would bring a second JOSE stack and a native library into every host that signs users in.
- **ASP.NET Core Identity's passkey handler.** Rejected: it needs a user manager and one RP ID for the host, and its own
  documentation scopes it to ASP.NET Core Identity.
- **A library behind an adapter package.** Rejected: the seam of item 1 already allows one, and shipping both would
  double what has to be tested.
- **The registrable parent domain as the RP ID.** Rejected: on the hosted platform, and wherever tenants are subdomains,
  each tenant's pages could then ask for every other tenant's credentials.
- **A setting for the RP ID.** Rejected: WebAuthn accepts only the issuer's host or a parent of it, and the parent is
  the option above.
- **WebAuthn's related origins, to carry passkeys to a new issuer.** Rejected: the old host would have to serve a list
  for as long as any credential names it, and a tenant that gives up an address loses that host.
- **Direct attestation with a list of allowed models.** Rejected: a browser can ask the end user for consent first,
  consumer and synced passkeys mostly send none, and it needs the metadata service and its trust anchors.
- **User verification `required`.** Rejected: it refuses security keys without a PIN and adds a third check to a
  password and a key.
- **A passkey in place of the password.** Rejected for the reasons of item 7.
- **Accepting a counter that doesn't advance, with a log entry.** Rejected: the one signal of a cloned key would then
  open the session it warns of.
- **Suspending the passkey when its counter doesn't advance.** Rejected: two responses out of order would cost the end
  user the credential.
- **The family's own verification, scoped to the issuer's host.** Chosen.

## Consequences

- The family owns the correctness of its verification. The published vectors, a test authenticator and a browser's
  virtual authenticator check it, and a change of WebAuthn is the family's to follow.
- A need for attestation is the sign to put a library behind the seam of item 1 instead of growing the package.
- Moving a tenant's issuer to another host leaves its passkeys unusable. Each end user signs in with another factor or
  enrolls again, so an operator announces the move.
- A tenant whose move between cells keeps its issuer keeps its passkeys.
- A tenant served at an IP address has authenticator apps only.
- Two tenants on one host appear as one site in a browser's list of passkeys, told apart by the account's name.
- An authenticator with only Ed25519 keys can't register with a host that doesn't register the family's EdDSA support.

## References

- [ADR-1566](1566-a-second-factor-is-a-registered-kind-that-a-sign-in-asks-for-through-one-seam.md): A second factor is
  a registered kind that a sign-in asks for through one seam
- [Web Authentication Level 3](https://www.w3.org/TR/webauthn-3/) §5.4, §5.9, §5.11, §6.1, §7.1, §7.2, §13.4, §15.1 and
  §16, read 2026-12-31
- [NIST SP 800-63B-4](https://pages.nist.gov/800-63-4/sp800-63b.html) §3.2.5, §4.1.3 and Appendix B, read 2026-12-31
- [Fido2](https://www.nuget.org/packages/Fido2) and [WebAuthn.Net](https://www.nuget.org/packages/WebAuthn.Net),
  nuget.org, read 2026-12-31
- [Passkeys in ASP.NET Core Identity](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/passkeys/),
  Microsoft, read 2026-12-31
- Issue [#1375](https://github.com/NCodeGroup/Identity/issues/1375)
