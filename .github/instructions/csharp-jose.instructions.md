---
description: "NCode.Identity C# conventions for JSON Web Tokens, JSON Web Keys, client certificates and protocol times."
applyTo: "src/NCode.Identity.OpenId.Client*/**/*.cs,src/NCode.Identity.OpenId.Authentication*/**/Tokens/**/*.cs,src/NCode.Identity.OpenId.Authentication*/**/Clients/**/*.cs,src/**/ClientCertificates/**/*.cs,src/**/Jwks/**/*.cs,src/**/Keys/**/*.cs,src/**/*Jwt*.cs,src/**/*Jwk*.cs,src/**/*JsonWebKey*.cs,src/**/*Assertion*.cs,src/**/*Claim*.cs,src/**/*Logout*.cs,src/**/*Request*Reader*.cs"
---

# C# conventions: JOSE

NCode.Identity's rules for JSON Web Tokens, JSON Web Keys, client certificates and protocol times. They add to
[`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and precedence they share.

- 👁 **A token the server issued is validated only through `IIssuedTokenValidator`.** Never build
  `JwtValidationParameters` for an access token, ID token, or `id_token_hint` the tenant minted. The seam states the
  tenant's algorithm allow-lists, keys, `typ`, issuer, lifetime, and session check in one place, and hand-built copies
  are how introspection came to report ID tokens as active access tokens and ignore revoked sessions. A caller adds only
  what it owns — the audiences it requires and the decryption keys of the resource server it acts for — through
  `AccessTokenValidationOptions`. See
  [ADR-1167](../../docs/decisions/1167-the-server-validates-the-tokens-it-issued-under-one-policy.md).
- ✅ **Read an RFC 7519 `NumericDate` (`exp`, `nbf`, `iat`, `auth_time`, a Unix-seconds parameter) strictly and
  range-guarded** — `JsonElement.TryGetNumericDate` / `TryGetPropertyNumericDate` for JSON (a number only, integer or
  fractional; never a string), `DateCoercion.TryParseNumericDate` for a claim value or parameter text, and
  `DateCoercion.TryFromNumericDate` for a number already in hand. They return `false` instead of throwing, so wire input
  can never fault the caller; `DateTimeOffset.FromUnixTimeSeconds`/`FromUnixTimeMilliseconds` are **banned** (`RS0030`)
  because they throw on out-of-range input. A time claim that is **present but invalid fails closed** — never read it as
  absent. Saturate (don't overflow) when adding a margin to an instant near `DateTimeOffset.MaxValue`, or compare the
  elapsed time instead (`now - instant - skew > limit`), which cannot overflow. See
  [ADR-1123](../../docs/decisions/1123-a-numericdate-and-a-whole-number-a-remote-party-sends-are-read-strictly-through-shared-readers.md)
  and
  [NCodeGroup/Jose ADR-1563](https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1563-a-numericdate-and-a-whole-number-a-remote-party-sends-are-read-strictly-through-the-readers-of-ncode-jose-json.md).
- **Read a count of seconds a remote party sends (`expires_in`, `interval`) with `JsonElement.TryGetWholeInt32` /
  `TryGetPropertyWholeInt32`, or `[JsonConverter(typeof(WholeInt32JsonConverter))]` on a serialized member** — never
  `JsonElement.TryGetInt32` or the serializer's default `int` handling. JSON has one number type, so a peer may write 60
  as `60.0` or `6e1`, which the BCL readers reject; the `NCode.Jose.Json` readers accept any whole value in `int` range
  and still refuse a non-zero fraction, a string, and an out-of-range number. See
  [ADR-1123](../../docs/decisions/1123-a-numericdate-and-a-whole-number-a-remote-party-sends-are-read-strictly-through-shared-readers.md)
  and
  [NCodeGroup/Jose ADR-1563](https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1563-a-numericdate-and-a-whole-number-a-remote-party-sends-are-read-strictly-through-the-readers-of-ncode-jose-json.md).
- **Stamp an instant that a JWT or a stored grant carries with `NCode.Jose.Time`'s whole-second helpers.** Use
  `TimeProvider.GetUtcNowWithPrecisionInSeconds()` (or `GetTimestampWithPrecisionInSeconds()` for ticks) and
  `WithPrecisionInSeconds()`, so a stored time equals the `NumericDate` it round-trips through. Reference the
  **`NCode.Jose.Time`** foundation package, the home of the whole-second helpers. A helper with service logic never
  lives in an `*.Abstractions` package; the pure form rules of the values a contract carries do. See
  [ADR-1500](../../docs/decisions/1500-every-package-names-one-capability-under-the-ncode-identity-prefix-as-an-abstractions-and-implementation-pair.md).
- **Bound a received JWT's lifetime through the lifetime requirement, never with ad-hoc `exp` arithmetic.** Cap a
  client-supplied JWT (assertion, request object) with `ValidateTokenLifetime(o => o.MaxLifetime = …)`, fed from a
  `Min`-merged `*_max_lifetime` setting; it measures from the earliest asserted `iat`/`nbf` (or now plus skew), so the
  client cannot game it. A replay record for such a JWT is retained until `exp` plus the **effective** `clock_skew`, not
  a fixed margin. See
  [ADR-1187](../../docs/decisions/1187-a-client-signed-jwt-is-short-lived-its-lifetime-capped-from-its-earliest-asserted-start.md).
- 👁 **Validate a received JWT only through `IJwtValidator`, stating its whole policy in the parameters.** Set
  `ValidSignatureAlgorithms` (and, for an encrypted token, `ValidKeyManagementAlgorithms`,
  `ValidContentEncryptionAlgorithms`, and `ValidCompressionAlgorithms = []`) from the governing setting, read at a trust
  boundary with `GetPermittedAlgorithms` so an **unset list permits nothing** — never `TryGetValue`-unset-means-all
  there. Name the decryption keys with `UseDecryptionKeys` (the recipient's keys, never the signer's); the validator
  never infers them. Never re-check `alg` by hand after validation in place of the allow-list — a check after decoding
  runs after the cryptography it must precede; an early check that only picks a precise error code is fine alongside it.
  The validator accepts only signed compact JWTs (a JWE only as a Nested JWT); there is no opt-in for `alg:none`. A
  validation handler fails with `JwtValidationContext.Fail(failureCode, reason)`, naming a `JwtValidationFailureCodes`
  value or a code of its own, and code that acts on why a token failed reads `JwtValidationResult.FailureCode` or a
  result's `FailureCode`, never the message text
  ([NCodeGroup/Jose ADR-1564](https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1564-a-jwt-validation-failure-carries-a-machine-readable-code-set-where-the-failure-is-detected.md),
  [ADR-1278](../../docs/decisions/1278-token-validation-failures-carry-a-machine-readable-code-set-where-the-failure-is-detected.md)).
  See
  [NCodeGroup/Jose ADR-1154](https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1154-jwts-are-validated-only-as-signed-tokens-by-requirements-and-handlers-under-the-callers-stated-policy.md).
- 👁 **Protect a JWT addressed to a client through `IClientJwtCredentialSelector`.** It signs with the algorithm the
  client registered (`*_signed_response_alg`) and encrypts to a public key the client published, within the client's
  effective `*_values_supported` ceilings, and fails with `server_error` rather than substitute an algorithm. Never pick
  "the first listed algorithm" for a client-addressed token, never encrypt one to a tenant or shared key, and never
  compress a JWT the server produces (RFC 8725 §3.6). Add a new kind of client-addressed JWT as a new
  `ClientJwtProtectionSettings` profile. See
  [ADR-1155](../../docs/decisions/1155-jwts-exchanged-with-a-client-follow-its-registered-metadata-within-its-effective-ceilings.md).
- 👁 **A key in a JOSE header carries only its public members.** An `epk` (RFC 7518 §4.6.1.1) or a DPoP `jwk` (RFC 9449
  §4.2) is written without any member its `JsonWebKeyTypeDescriptor.PrivateMembers` lists, and a received one that
  carries such a member is refused: a header is readable by anyone holding the token, so an ephemeral private key there
  discloses the content encryption key. A test that reads a private member back out of a produced token is asserting the
  defect, not the behavior.
- 👁 **Bring a client's key in through `IClientKeyImporter`, and read a client's keys through `IClientKeyResolver`.** A
  client's public keys come from one source — the keys stored for it or the keys it publishes at its `jwks_uri`, never
  both — and every entry point (dynamic registration, the `jwks_uri` fetch, the management API) imports a key under one
  policy: a public key of a registered key type, no private or symmetric member, a `use` / `key_ops` / `alg` that agree
  with each other and the key, and a `kid` unique among the client's keys. Never call `ISecretImporter` directly for a
  client's key, never read `OpenIdClient.SecretKeys` for a client's public keys (it ignores the `jwks_uri`), and never
  use a key's `kid` as its secret identifier: a `kid` is the owner's name for the key (`PersistedSecret.KeyId`), while a
  secret identifier is globally unique. See
  [ADR-1161](../../docs/decisions/1161-every-owners-public-keys-have-one-source-and-are-imported-under-one-key-policy.md).
- 👁 **Read and write every JSON Web Key through NCode.Jose's JSON Web Key projections.** Screen a key's JSON object
  with `IJsonWebKeyProjectionCatalog.ContainsPrivateKeyMaterial` before building it, then build it and match its key
  type with `TryCreateJsonWebKey`, which applies the rules of the key type its `kty` names and reports that key type's
  `IJsonWebKeyProjection`, or `null` for a `kty` no key type registers; the projection's `ReadPublicKey` reads it into
  the material the key type's descriptor imports, and its `ExportPublicKey` writes a key's public JWK. Never keep a list
  of private member names, look a key type up yourself or `switch` over `kty` values: the screen judges a key whose
  `kty` is missing or names no registered key type against every registered key type's private members, so it fails
  closed. `IClientKeyImporter`, the protocol client's import of a provider's JSON Web Key Set and `IPublicJwksReader`
  read keys this way, and every JWKS endpoint writes them this way. See
  [ADR-1161](../../docs/decisions/1161-every-owners-public-keys-have-one-source-and-are-imported-under-one-key-policy.md),
  [NCodeGroup/Jose ADR-1592](https://github.com/NCodeGroup/Jose/blob/v0.9.0/docs/decisions/1592-the-key-model-is-the-product-ncode-secrets-in-a-repository-of-its-own-and-a-keys-json-web-key-form-is-ncode-joses.md).
- 👁 **Read a client's certificate only through `IClientCertificateResolver`.** It is the one place that knows where the
  deployment's certificate comes from: the connection under direct TLS, and behind a proxy only the trusted forwarded
  header, decoded by the `IClientCertificateHeaderDecoder` registered for the configured format. Never read
  `HttpContext.Connection.ClientCertificate` or a forwarded header directly — behind a proxy the connection's
  certificate is the proxy's. A forwarded value that cannot be decoded is `invalid_request`, never an absent
  certificate: a present-but-malformed credential fails visibly instead of looking like one that was never sent. See
  [ADR-1172](../../docs/decisions/1172-a-forwarded-client-certificate-is-decoded-by-the-decoder-registered-for-its-format.md).
- **Give a typed `Claim` its value in the declared type's XML Schema lexical form** — numbers via
  `value.ToString(CultureInfo.InvariantCulture)`, never culture-formatted (`"1,000"`). The JWT claim ⇄ JSON mapping
  (`ClaimValueMapper`, the single place a `Claim.ValueType` is interpreted) parses each value strictly in its declared
  type and emits a value outside it as a verbatim string. See
  [NCodeGroup/Jose ADR-1122](https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1122-jwt-claim-values-map-to-and-from-json-by-their-declared-type-alone.md).
