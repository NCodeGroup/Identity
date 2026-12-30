# NCode.Identity.Secrets.Persistence

Stored secrets for NCode.Identity: each owner's secrets and the grant payloads are protected by a key hierarchy of data
keys under master keys wrapped by an external root key. The package holds the secret serializer, generator and importer,
the master-key protection and rotation, the local key wrapper, the adapter that makes each NCode.Secrets key wrapper a
root key provider, and the verifiers of shared secrets that are stored as one-way hashes.

## Registration

`builder.AddPersistenceLibrary()` extends the `IServiceBuilder<SecretsLibrary>` that `AddSecretsLibrary()` returns,
registers the secret serializer, generator, importer and protection services, and returns
`IServiceBuilder<SecretPersistenceLibrary>`. Each `IRemoteKeyWrapper` that is registered becomes a root key provider of
the same name, which `SecretProtection:RootKeyId` gives its key. A host that stores no secrets, such as the global
directory, calls `AddSecretKeyFormats()` instead, which registers only the stateless serializer, importer and public key
set reader.

## Related Packages

- `NCode.Identity.Secrets.Persistence.Abstractions` holds the contracts this package implements.
- `NCode.Identity.Secrets.RemoteKeys` registers the key wrappers that wrap the root key in a key management service.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [Secrets and the key hierarchy](https://identity.ncode.io/concepts/secrets-and-keys/)
- [Remote keys](https://identity.ncode.io/concepts/remote-keys/)
- [Key rollover](https://identity.ncode.io/concepts/key-rollover/)
- [ADR-1235](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md):
  stored secrets and grant payloads are protected by a key hierarchy under an external root key.
- [ADR-1407](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1407-a-master-key-rotates-its-data-keys-are-rewrapped-and-it-is-destroyed-once-unnamed.md):
  a master key rotates, its data keys are rewrapped, and it is destroyed once unnamed.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
