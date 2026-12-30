# 1542. Every call to a key management service is NCode.Secrets', and NCode.Identity wraps root keys through one vendor-neutral adapter

- **Status:** Accepted
- **Date:** 2026-12-06
- **Deciders:** NCode Group

## Context

NCode.Identity uses a key management service in two roles. The service holds the keys that sign and decrypt for tenants,
protocol clients and BFFs
([ADR-1471](1471-a-tenants-signing-and-encryption-keys-can-be-held-in-a-key-management-service.md),
[ADR-1479](1479-a-protocol-clients-and-a-bffs-keys-can-be-held-in-a-key-management-service.md)), and it wraps the master
keys of the stored-secret hierarchy under a root key, the deployment's
([ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md)) or a
tenant's own ([ADR-1414](1414-a-tenant-can-wrap-its-master-keys-under-a-root-key-it-controls.md)). The first role is the
NCode.Secrets product's remote key contracts, such as `IRemoteKeyManager` and `IRemoteKeySigner`, which a package for
each service, `NCode.Secrets.<Vendor>`, implements as `IRemoteKeyService`s that `IRemoteKeyServiceCatalog` finds by
contract type.

These forces shape where the second role lives:

- **The roles are different capabilities.** Signing uses an asymmetric key and no context. Wrapping uses a symmetric key
  where the service has one, binds a context to the ciphertext, and may reach the key through an identity its holder
  grants. They need different permissions, and a key serves one of them.
- **What is hard about a service is the same in both roles.** Its client, credentials, retries, key identifiers,
  response checks and the meaning of each failure do not depend on the role. Two copies drift: a retry, a check or an
  exception type that one role has and the other lacks is a defect in the call that every stored secret depends on.
- **Policy is NCode.Identity's.** Which key wraps which owner's master keys, the context that binds them, where keys may
  be held, the recovery copy and the stored form of a wrapped key are secrets management's
  ([ADR-1539](1539-secrets-management-is-ncode-identity-secrets-abstractions-over-the-ncode-secrets-key-model-and-neither-product-references-it.md)).
  None of them names a vendor.
- **A product sees only its own uses.** A helper in NCode.Secrets that only NCode.Identity calls looks unused there, and
  a release can remove it.
- **More services are wanted** ([#173](https://github.com/NCodeGroup/Identity/issues/173)), so whatever one service
  costs is paid again for each.
- **NCode.Secrets references no NCode.Identity package, and its callers implement its interfaces.** A member added to an
  interface that callers implement breaks them, so a new capability gets a contract of its own.

## Decision

**NCode.Secrets holds every call to a key management service. Wrapping under a key a service holds is a contract of its
own there, `IRemoteKeyWrapper`, which each vendor package implements beside its other contracts, and NCode.Identity
wraps root keys through one adapter over that contract that names no vendor.**

1. **One package per service, both roles in it.** `NCode.Secrets.<Vendor>` holds the service's client, credentials, call
   settings, identifier rules and delegated access, and implements each contract its service supports.
   `IRemoteKeyWrapper` is in `NCode.Secrets.Abstractions`. A service that only wraps, or only signs, implements one of
   the two. The roles are registered separately, so a host that signs never registers a wrapper.
2. **What NCode.Identity relies on.** A record of NCode.Secrets decides the shape of `IRemoteKeyWrapper`. The adapter
   needs these properties of it:
   - Each call names its key, so the contract has no configured key. A wrap reports the identifier that unwraps the
     result without any configuration.
   - A call may carry an access: the identity to take on, the binding its trust can require, and the session name the
     key's holder sees in its audit log. The syntax of a key identifier and of an identity can be checked without
     reaching the service.
   - A call carries a context and the label a service that names context entries stores it under. The service binds the
     context where it can.
   - A key identifier yields the region or location it names, or none.
   - Results go to a writer the caller supplies, which is not advanced on failure.
   - Only a ciphertext or context the service rejects is a `CryptographicException`. A response that fails an integrity
     check is an `IOException`. Every other failure propagates unchanged, so an outage is never read as a wrong key.
   - Each call is traced and measured as a remote key call is.
3. **No vendor code in NCode.Identity.** No package here references a key management service's SDK, builds its requests
   or parses its identifiers. `NCode.Identity.Secrets.RemoteKeys` is the one package that names the vendors, and it only
   registers them: `AddRemoteKeyProvidersIfConfigured(configuration)` and `AddRemoteKeyWrappers(configuration)`, both on
   `IServiceBuilder<SecretsLibrary>`.
4. **One adapter.** `NCode.Identity.Secrets.Persistence` holds the internal adapter that makes a registered
   `IRemoteKeyWrapper` a root key provider. It supplies the configured key, the context and its label, the session name,
   the residency check and the stored text form. Its rules are
   [ADR-1260](1260-a-key-wrapper-is-one-open-contract-and-one-adapter-wraps-under-the-keys-of-every-key-management-service.md)'s.
5. **Key residency is one rule for both roles.** The adapter refuses any key, configured or named by an owner, whose
   location `KeyResidencyOptions.CloudRegions` does not list. `NCode.Identity.Secrets.RemoteKeys` replaces each
   provider's own list of allowed regions or locations with the same regions, in every host that registers a provider
   through it. A key whose identifier names no location, such as an Azure Key Vault key, cannot be checked and is
   allowed. A composition that names no region leaves each provider's list as configured.
6. **Registration.** The identity server registers every key wrapper without a gate, because a wrapper does nothing
   until the root or an owner selects it, and each remote key provider only when its section exists
   ([ADR-1474](1474-ncode-identity-names-each-remote-keys-group-under-its-own-prefix-and-each-host-registers-the-providers-its-role-needs.md)).
   A host built on the library that uses one service references that service's NCode.Secrets package and registers its
   wrapper directly.

## Options considered

| Force | A key-wrapper package per service here | `IKeyWrapper` moves to NCode.Secrets | Wrap methods on the provider contract | A wrap contract there, one adapter here |
| --- | --- | --- | --- | --- |
| Vendor code in one place | No: about 430 lines a service here, over the client there | Yes | Yes | Yes |
| Policy stays in NCode.Identity | Yes | No: the configured key, its setting names and the stored form go with it | Yes | Yes |
| Separate capabilities | Yes | Yes | No | Yes |
| Breaks callers of NCode.Secrets | No | No | Yes: everyone who implements a provider | No: a new contract in NCode.Secrets 2.0.0 |
| Cost of another service | Two packages in two products | One package | One package | One package |
| A wrapping fix ships in | One release | Two releases | Two releases | Two releases |

- **A key-wrapper package for each service in NCode.Identity, over NCode.Secrets' client.** Rejected: sharing the client
  alone leaves the retries, response checks and error mapping in two copies, and every service costs a package in each
  product.
- **`IKeyWrapper` and its implementations in NCode.Secrets.** Rejected: that contract is the root role. It reports
  problems with the deployment's settings and returns the form the `MasterKeys` table stores.
- **Wrap and unwrap as members of the provider contract.** Rejected: it joins two capabilities, breaks every provider
  written outside the product, and the key ring provider, whose keys an operator creates for signing and decryption,
  would have to throw.
- **A wrap contract in NCode.Secrets and one adapter in NCode.Identity (chosen).** It separates the vendor's call from
  the policy, which is the line along which the two change.

## Consequences

- A service is learned, tested and fixed in one package, and both roles get the fix.
- Another service is one NCode.Secrets package. NCode.Identity gains a registration line and no logic.
- A change to a vendor's wrap call needs an NCode.Secrets release, which NCode.Identity then takes
  ([ADR-1545](1545-ncode-identity-takes-the-ncode-jose-and-ncode-secrets-products-releases-through-directory-packages-props.md)).
- `IRemoteKeyWrapper` is part of NCode.Secrets 2.0.0, a major release, so NCode.Identity needs NCode.Secrets 2.0.0 or
  later ([#1296](https://github.com/NCodeGroup/Identity/issues/1296)).
- A host that only signs with a service's keys also carries that package's wrapping code, unregistered. It adds no
  dependency, because both roles use the same SDK.
- A root key outside the cell's cloud regions stops the host as it starts.
- The decision holds while both roles retry and report a failure alike, and a new service needs no logic here.
- Smell: a key management service's SDK type, an ARN or a vault URL parsed in NCode.Identity, or an NCode.Secrets
  package that reads a deployment's root key settings.

## References

- [ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md) —
  the key hierarchy and the root key
- [ADR-1260](1260-a-key-wrapper-is-one-open-contract-and-one-adapter-wraps-under-the-keys-of-every-key-management-service.md)
  — the key wrapper contract and the adapter
- [ADR-1414](1414-a-tenant-can-wrap-its-master-keys-under-a-root-key-it-controls.md) — the root key an owner brings
- [ADR-1539](1539-secrets-management-is-ncode-identity-secrets-abstractions-over-the-ncode-secrets-key-model-and-neither-product-references-it.md)
  — secrets management over the key model
- [NCodeGroup/Secrets ADR-1568](https://github.com/NCodeGroup/Secrets/blob/v2.0.0/docs/decisions/1568-a-remote-key-provider-is-described-by-data-and-reads-signs-and-decrypts-by-key-identifier.md)
  — the remote key provider contract and what its failures mean
- [NCodeGroup/Secrets ADR-1569](https://github.com/NCodeGroup/Secrets/blob/v2.0.0/docs/decisions/1569-each-key-management-service-has-a-remote-key-provider-package-whose-client-is-its-public-seam.md)
  — the provider package of each service
- [NCodeGroup/Secrets ADR-1745](https://github.com/NCodeGroup/Secrets/blob/v2.0.0/docs/decisions/1745-a-key-is-wrapped-under-a-services-key-through-a-contract-of-its-own-that-says-whether-it-binds-a-context.md)
  — the `IRemoteKeyWrapper` contract
- [NCodeGroup/Secrets ADR-1750](https://github.com/NCodeGroup/Secrets/blob/v2.0.0/docs/decisions/1750-a-remote-key-capability-is-found-by-its-contract-type-from-registered-contracts.md)
  — a capability found by its contract type
- [`NCode.Identity.Secrets.RemoteKeys`](../../src/NCode.Identity.Secrets.RemoteKeys/DefaultRegistration.cs) — the
  registration of the vendors
- [`KeyResidencyOptions`](../../src/NCode.Identity.Secrets.Abstractions/Options/KeyResidencyOptions.cs) — the
  deployment's cloud regions
- [#173](https://github.com/NCodeGroup/Identity/issues/173) (more services)
