# NCode.Identity.Cryptography

The default implementation of NCode.Identity's cryptography service: random bytes, random keys and hashing under the
framework's algorithm names, each key and hash written as text in an NCode.Buffers `BinaryTextFormat`.

## Registration

`services.AddCryptographyLibrary()` registers `ICryptoService` and returns `IServiceBuilder<CryptographyLibrary>`, which
`AddOpenIdCoreLibrary(…)` takes as a prerequisite.

## Related Packages

- `NCode.Identity.Cryptography.Abstractions` holds the contracts this package implements.
- `NCode.Identity.OpenId.Core` composes it.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1190](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1190-hashing-names-the-framework-algorithm-and-text-is-an-ncode-buffers-binary-text-format.md):
  hashing names the framework algorithm, and text is an NCode.Buffers binary text format.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
