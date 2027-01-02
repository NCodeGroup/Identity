# NCode.Identity.WebAuthn

Web Authentication (WebAuthn) verification for NCode.Identity: the options of a passkey's registration and sign-in, and
the checks of WebAuthn §7.1 and §7.2 over the platform's cryptography, without attestation.

## Registration

`AddWebAuthnLibrary()` registers the ceremonies and the signature algorithms, and returns the library's builder.

## Related Packages

- `NCode.Identity.WebAuthn.Abstractions` holds the contracts this package implements.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
