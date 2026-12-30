# 1260. A key wrapper is one open contract, and one adapter wraps under the keys of every key management service

- **Status:** Accepted
- **Date:** 2026-11-08
- **Deciders:** NCode Group

## Context

[ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md) wraps
every master key under an external root key, and the recovery key wraps it a second time. Several wrappers do the same
job: an ephemeral one for development, a local one, an offline recovery one, and one that reaches a key management
service. The first three hold their key in the process. The last holds only the name of a key and asks a service.

A deployment on AWS, Azure or Google Cloud keeps its root key in its own cloud's key management service, audited by that
cloud's logs and reached through the same keyless workload identity as its other resources, rather than in an account
elsewhere that exists for one key. The services differ in what a wrap call can bind. AWS KMS and Google Cloud KMS
encrypt under a symmetric key with a context they check on decryption. An Azure Key Vault vault, Standard or Premium,
holds no symmetric keys: it wraps with RSA keys, and its RSA-OAEP takes no associated data; only a Managed HSM adds AES
keys. Their keyless credentials differ too: Microsoft Entra workload identity federation fetches the cluster issuer's
discovery document and signing keys itself, so the issuer must be publicly discoverable, while a Google workload
identity pool provider can hold the cluster's uploaded JWKS, so its issuer need not be public.

The NCode.Secrets product makes the calls to each service, behind its `IRemoteKeyWrapper`
([ADR-1542](1542-every-call-to-a-key-management-service-is-ncode-secrets-and-ncode-identity-wraps-root-keys-through-one-vendor-neutral-adapter.md)).
This record decides what NCode.Identity puts in front of it.

## Decision

**A key wrapper is one open contract, `IKeyWrapper`, in the secrets abstractions. The wrappers that hold their own key
implement it, and one adapter implements it over every key management service that NCode.Secrets reaches.**

1. **Contract and home.** `IKeyWrapper` (`Name`, `GetConfigurationFailures`, `WrapAsync`, `UnwrapAsync`), the DTO
   `WrappedKey` (`WrapperName`, `KeyId`, `Ciphertext`), the name constants `KeyWrapperNames` and the decoder
   `WrappedKeyCiphertext` live in `NCode.Identity.Secrets.Abstractions`, folder `KeyWrapping/`, namespace
   `NCode.Identity.Secrets.KeyWrapping`. The contract types need only the BCL and `NCode.Buffers`, whose
   `BinaryTextEncoding` `WrappedKeyCiphertext` decodes through. `UnwrapAsync` writes the key into a caller-supplied
   `IBufferWriter<byte>`, because a caller cannot know an unwrapped key's length in advance; it advances the writer only
   on success and zeroes what it wrote on failure
   ([ADR-1266](1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md)).
2. **Two seams, one for each kind of key.** A package that adds a key management service implements NCode.Secrets'
   `IRemoteKeyWrapper` and is then both a root key provider and one that owners may choose. A package whose wrapper
   holds its own key implements `IKeyWrapper`. Both sets are open
   ([ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md)). The internal catalog, `IKeyWrapperCatalog`, holds
   them under one set of names and refuses a name registered twice. A service's name is its NCode.Secrets name, such as
   `aws-kms`, so `KeyWrapperNames` holds only `ephemeral` and `local`.
3. **The root role is selection by name.** `SecretProtection:RootKeyProvider` picks the root among all the catalog's
   wrappers; there is no marker interface. `SecretProtection:RootKeyId` names the key when the root is a key management
   service, in the form that service uses. It is required then, and refused for a wrapper that holds its own key, so a
   setting is never silently ignored. "Root key provider" names only the role: it stays in the settings, the
   `MasterKeys` columns and operator-facing messages.
4. **Wrappers that hold their key.** `EphemeralKeyWrapper` and `LocalKeyWrapper` are built into
   `NCode.Identity.Secrets.Persistence` over the AES-GCM primitive `AesGcmKeyWrap`, which is named as JOSE's
   `IAesKeyWrap` is, because it is a primitive, not an `IKeyWrapper`. `LocalKeyWrapper` reads its key from the
   `SecretProtection:RootKeyProviders:Local` section.
5. **The recovery wrapper only wraps.** `RecoveryKeyWrapper` (`recovery-rsa-oaep-256`) implements the internal
   `IRecoveryKeyWrapper : IKeyWrapper`, whose one extra member is `bool IsConfigured`. It ignores the context (RSA-OAEP
   in .NET takes no label) and throws `NotSupportedException` from `UnwrapAsync`, because its private key is offline. It
   is not registered as an `IKeyWrapper`, so it is never selected as the root.
6. **One adapter reaches every service.** The internal `RemoteKeyWrapperAdapter` in `NCode.Identity.Secrets.Persistence`
   implements `IKeyWrapper` over one `IRemoteKeyWrapper`, and the catalog builds one for each that is registered. It
   also wraps and unwraps under a key an owner names, through the owner's access
   ([ADR-1414](1414-a-tenant-can-wrap-its-master-keys-under-a-root-key-it-controls.md)). Both paths call one private
   method, so they cannot differ. The adapter:
   - passes the context under the label `ncode-identity:root-context`, which AWS KMS records as the key of its
     encryption context entry, so an IAM policy can require it;
   - passes the session name `ncode-identity-root-key` with an access;
   - refuses a key, configured or named, outside the deployment's cloud regions, by the residency rule of ADR-1542;
   - stores the wrapped bytes as unpadded base64url text, with the identifier the service reported.
7. **One text form.** `WrappedKeyCiphertext` (`GetByteCount`, `Decode`, `Rent`) is the one decoder of a stored
   ciphertext. The adapter and `AesGcmKeyWrap` encode, and it decodes, through `BinaryTextEncoding` in
   `BinaryTextFormat.Base64UrlStrict`, which refuses padding, whitespace, illegal characters and non-zero trailing bits:
   empty or invalid text throws `CryptographicException`, and a destination span that is too short throws
   `ArgumentException`. A format's own structural checks, such as AES-GCM's minimum length, stay with that format.
8. **A service is inert until selected.** A registered service is used only when the root, an owner's root provider or a
   remote key provider selects it. Its key is checked only for a selected root, by `GetConfigurationFailures`, which
   `DefaultKeyWrapperCatalog` collects as the host starts. No client or credential is created before the first wrap or
   unwrap, and credentials come only from the SDK's keyless chain, never from configuration.
9. **What a root key is in each service.**

   | Provider | `SecretProtection:RootKeyId` | Key | Context |
   | --- | --- | --- | --- |
   | `aws-kms` | the ARN of a key or an alias | symmetric | bound by the service |
   | `google-cloud-kms` | a crypto key name without a version | symmetric, `ENCRYPT_DECRYPT` | bound by the service |
   | `azure-key-vault` | a key identifier, with or without a version | RSA, 3072 bits or more, wrapped with `RSA-OAEP-256` | not bound |

   Each wrapped key records the exact key or version that wrapped it, so rotating a key in its service leaves older
   master keys unwrapping. Where the service binds no context, the master key's key-check value binds it to its owner
   and version. An RSA key under 3072 bits is refused, because the root protects master keys for as long as their data
   lives. How each service is called, checked and retried is NCode.Secrets'.
10. **JOSE stays separate.** The JOSE `KeyManagementAlgorithm` family is a synchronous algorithm over local key material
    whose formats RFC 7518 fixes and which writes `iv`, `tag`, `epk` and `p2s` into the JWE header. A key wrapper holds
    or reaches its key, is asynchronous because a call to a service is, and returns self-contained storable text whose
    format the stored master keys fix. They share only BCL one-liners, so no code is extracted.
11. **Chart.** `secretProtection.awsKms`, `secretProtection.azureKeyVault` and `secretProtection.googleCloudKms` hold
    each vendor's key and workload identity, and the chart renders the selected root's key as
    `SecretProtection__RootKeyId`. A pod mounts a vendor's credentials only when that vendor is the root, a listed
    owner-root provider or an enabled remote provider, and a malformed key identifier, key name or workload identity
    pool provider is refused before the release renders
    ([ADR-1458](1458-the-host-chart-deploys-the-server-and-an-opt-in-management-console-and-refuses-unsafe-releases.md)).
    It sets `AZURE_TOKEN_CREDENTIALS=WorkloadIdentityCredential`, so a Production pod tries one Azure credential.

## Options considered

- **The contract in the persistence abstractions.** A consumer would have to depend on persistence to use a contract
  that has nothing to do with persisted-secret data. Rejected.
- **A new package for the contract.** Three small types that need only the BCL and `NCode.Buffers` do not justify a
  package, and `NCode.Identity.Secrets.Abstractions` already holds secrets management's contracts over the key model
  ([ADR-1539](1539-secrets-management-is-ncode-identity-secrets-abstractions-over-the-ncode-secrets-key-model-and-neither-product-references-it.md)).
  Rejected.
- **NCode.Secrets' `IRemoteKeyWrapper` as the only contract.** A local key would have to accept a key identifier, an
  access and a location that mean nothing to it. Rejected.
- **An implementation of `IKeyWrapper` for each service.** Each would repeat the configured key, the named key, the
  residency check, the text form and the argument checks, which are the same for every service. Rejected.
- **JOSE's `KeyManagementAlgorithm` as the contract.** It is synchronous over local key material with formats fixed by
  RFC 7518, whereas a wrapper is asynchronous, reaches a key it does not hold and returns storable text. Rejected.
- **A marker interface for the root role.** The root is chosen by name through configuration, so any registered wrapper
  can serve it; a marker adds a type without adding a rule. Rejected.
- **A settings section for each service** (`KeyArn`, `KeyId`, `KeyName`). They hold one value under three names, only
  one is ever read, and another service would need another options class. Rejected for one `RootKeyId`.
- **An Azure hybrid: an RSA-wrapped AES key, and local AES-GCM to bind the context.** It binds the context as the other
  clouds do, but it is a bespoke wrapped-key format for a binding the key-check value already gives, and one that Key
  Vault would never see or log. Rejected.
- **A Managed HSM AES key as the Azure default.** Symmetric like the other cloud roots, but a Managed HSM costs about
  $2.3k per month, far more than a key in a vault. Rejected as the default; a Managed HSM RSA key works.
- **Credentials in the options** (a client secret, certificate or service-account key). A stored, long-lived credential
  is what [ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md) rules out, and
  each SDK's chain resolves keyless workload identity already. Rejected.
- **One contract for the root role, with one adapter over NCode.Secrets' wrap contract.** Chosen.

## Consequences

- The master key factory wraps under the root and then under the recovery key through the same contract.
- Every stored wrapped key is refused with the same exception and message when its text is malformed.
- A package that adds a service to NCode.Secrets is a root key provider here without any code in NCode.Identity.
- A deployment keeps its root key in its own cloud, where that cloud's audit logs record every unwrap. Rotating the key
  needs no configuration change while the identifier carries no version; master keys keep unwrapping under their
  recorded version as long as it stays enabled.
- An Azure root key is RSA, so unlike the symmetric `aws-kms`, `google-cloud-kms` and `local` roots it is not
  quantum-resistant. Azure neither binds nor logs the owner: Key Vault cannot refuse a wrapped key presented for another
  owner, which only the key-check value catches after the unwrap.
- Azure needs a publicly discoverable service-account issuer; Google does not, but its pool provider trusts only the
  JWKS uploaded to it, so the cluster's signing keys must be uploaded again whenever they change.
- The reference host registers all three services, so its image carries the AWS, Azure and Google SDKs; a host built on
  the library references only the package it uses.
- The adapter's tests use one fake `IRemoteKeyWrapper`; each service's checks and error mapping are tested in
  NCode.Secrets, and the chart's tests cover the credential wiring.

## References

- [ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md) —
  the key hierarchy and the root role.
- [ADR-1542](1542-every-call-to-a-key-management-service-is-ncode-secrets-and-ncode-identity-wraps-root-keys-through-one-vendor-neutral-adapter.md)
  — the calls to each service, and key residency.
- [ADR-1414](1414-a-tenant-can-wrap-its-master-keys-under-a-root-key-it-controls.md) — the root key an owner brings.
- [ADR-1150](1150-vocabularies-are-open-unless-provably-closed.md) — open vocabularies.
- [ADR-1266](1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md) —
  the writer-based producer and its sizing method.
- [ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md) — no long-lived
  credentials.
- [ADR-1458](1458-the-host-chart-deploys-the-server-and-an-opt-in-management-console-and-refuses-unsafe-releases.md) —
  the chart refuses a release that the host would refuse.
- [`IKeyWrapper`](../../src/NCode.Identity.Secrets.Abstractions/KeyWrapping/IKeyWrapper.cs) and
  [`DefaultKeyWrapperCatalog`](../../src/NCode.Identity.Secrets.Persistence/Protection/DefaultKeyWrapperCatalog.cs) —
  the contract and the catalog.
- Issue [#652](https://github.com/NCodeGroup/Identity/issues/652).
- Microsoft, "Key types, algorithms, and operations" (Key Vault and Managed HSM wrap algorithms).
