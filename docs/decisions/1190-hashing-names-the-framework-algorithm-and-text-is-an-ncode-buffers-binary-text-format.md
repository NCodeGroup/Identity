# 1190. Hashing names the framework algorithm, and text is an NCode.Buffers binary text format

- **Status:** Accepted
- **Date:** 2026-10-20
- **Deciders:** NCode Group

## Context

`ICryptoService` hashes values and writes random keys and hashes as text for the subject identifier, the PKCE `S256`
challenge, the session state, the persisted-grant key and every generated key or resource id.

Neither the set of hash algorithms nor the set of text encodings is closed under the three-part test of
[ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md). A token hash for a `*384` algorithm needs SHA-384, and
the framework already hashes the SHA-3 family. A closed set of algorithms would fix each member only because the
implementation is a `switch`, and an enum whose values are digest lengths would encode the length in its ordinal.

NCode.Buffers, the family's buffer package that every NCode.Identity package already takes, owns the family's text
encodings: `BinaryTextFormat` names Base64, Base64url, strict Base64url and lower- and uppercase hexadecimal, and
`BinaryTextEncoding` encodes, decodes and validates each of them, with the sensitive-buffer handling the family needs.
No package of the family, and no consumer, registers an encoding of its own. A seam of registered encoders under string
names would keep a second copy of a vocabulary NCode.Buffers already owns, and a format a family package needs, such as
Base32 for TOTP secrets or human-typed codes, belongs in NCode.Buffers, where its decoder and validator live beside its
encoder.

## Decision

1. **A hash algorithm is the framework's `HashAlgorithmName`.** `ICryptoService.HashValue` takes a
   `System.Security.Cryptography.HashAlgorithmName`, the open name vocabulary that RSA, ECDsa and PBKDF2 already use.
   `DefaultCryptoService` computes the digest with `CryptographicOperations.TryHashData`, so every algorithm the
   framework implements works without a library change, SHA-384 and the SHA-3 family included, and the digest length
   comes from the framework, not from an ordinal. An unknown algorithm name fails with the framework's
   `CryptographicException`. A deployment that needs an algorithm the framework does not implement replaces
   `ICryptoService`.
2. **Text is an NCode.Buffers `BinaryTextFormat`.** `ICryptoService.GenerateKey` and both `HashValue` overloads take a
   `BinaryTextFormat`, and `DefaultCryptoService` writes the text with `BinaryTextEncoding`. NCode.Identity holds no
   encoder type, no encoding names and no encoder registrations, and `AddCryptographyLibrary` registers `ICryptoService`
   alone. A caller that only encodes bytes it holds calls `BinaryTextEncoding` itself.
3. **A new text format is added to NCode.Buffers.** A format a family package needs, such as Base32, is a
   `BinaryTextFormat` member with its encoder, decoder and validator in NCode.Buffers, which every package of the family
   then shares.

## Options considered

- **Enums of NCode.Identity's own.** Rejected: each added algorithm or encoding is a change to NCode.Identity, and an
  encoding enum would copy the one NCode.Buffers owns.
- **A library-owned hash-algorithm registry.** Rejected: the framework already defines the open vocabulary and the
  implementation, so a second registry repeats it and can drift from what the framework supports.
- **String encoding names, each the name of a registered `IBinaryEncoder`.** Rejected: no package of the family or
  consumer registers an encoding, so the seam keeps a second copy of NCode.Buffers' vocabulary, its registrations and
  their tests for an extension nothing makes, and an encoder registered there would encode only, with no decoder or
  validator beside it.
- **The framework's `HashAlgorithmName` and NCode.Buffers' `BinaryTextFormat`, chosen.** The algorithm vocabulary stays
  the framework's and the text vocabulary stays NCode.Buffers', each owned once.

## Consequences

- `ICryptoService` takes a `HashAlgorithmName` and a `BinaryTextFormat`.
- SHA-384 and the SHA-3 family are available to every caller of `ICryptoService`.
- A mock of `ICryptoService` matches the format by its `BinaryTextFormat` value and the algorithm by `HashAlgorithmName`
  value equality.
- Base32, or any other format, reaches NCode.Identity through an NCode.Buffers release.

## References

- [ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md): vocabularies are open unless provably closed.
- [RFC 4648](https://www.rfc-editor.org/rfc/rfc4648): the Base64, Base64url and Base16 encodings.
- `src/NCode.Identity.Cryptography.Abstractions/ICryptoService.cs` and
  `src/NCode.Identity.Cryptography/DefaultCryptoService.cs`.
