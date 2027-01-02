# NCode.Identity.WebAuthn.Abstractions

The contracts of NCode.Identity's Web Authentication (WebAuthn) verification. They know no tenant, account or OpenID
type.

The ceremonies (`IWebAuthnCeremonies`) create the options of a passkey's registration and sign-in and verify the
responses the browser gives back. The requests (`WebAuthnRegistrationOptionsRequest`,
`WebAuthnAuthenticationOptionsRequest`, `WebAuthnRegistrationVerificationRequest` and
`WebAuthnAuthenticationVerificationRequest`) carry the relying party, the user, the challenge and the credentials, and
the results (`WebAuthnRegistrationResult` and `WebAuthnAuthenticationResult`) carry the verified credential or one of
the `WebAuthnErrors`.

The registered signature algorithms (`IWebAuthnSignatureAlgorithm`) are found by their COSE identifier, and the
`WebAuthnLibrary` marker names the library's builder.

## Registration

The package holds contracts only and registers nothing: `NCode.Identity.WebAuthn` registers the ceremonies and the
signature algorithms.

## Related Packages

- `NCode.Identity.WebAuthn` is the implementation.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1568](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1568-a-passkey-is-a-second-factor-scoped-to-its-tenants-issuer-host.md):
  a passkey is a second factor scoped to its tenant's issuer host.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
