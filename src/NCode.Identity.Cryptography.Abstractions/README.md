# NCode.Identity.Cryptography.Abstractions

The contracts of NCode.Identity's cryptography service: `ICryptoService` for random bytes, random keys and hashing, each
key and hash written as text in an NCode.Buffers `BinaryTextFormat`, with the `CryptographyLibrary` marker.

## Registration

The package holds contracts only and registers nothing: `AddCryptographyLibrary()` from `NCode.Identity.Cryptography`
registers their implementations.

## Related Packages

- `NCode.Identity.Cryptography` is the implementation.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1190](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1190-hashing-names-the-framework-algorithm-and-text-is-an-ncode-buffers-binary-text-format.md):
  hashing names the framework algorithm, and text is an NCode.Buffers binary text format.
- [ADR-1150](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1150-vocabularies-are-open-unless-provably-closed.md):
  vocabularies are open unless provably closed.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
