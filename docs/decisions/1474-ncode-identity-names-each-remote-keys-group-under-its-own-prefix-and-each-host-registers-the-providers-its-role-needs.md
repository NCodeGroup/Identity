# 1474. NCode.Identity names each remote key's group under its own prefix, and each host registers the providers its role needs

- **Status:** Accepted
- **Date:** 2026-12-06
- **Deciders:** NCode Group

## Context

[ADR-1471](1471-a-tenants-signing-and-encryption-keys-can-be-held-in-a-key-management-service.md) holds a tenant's keys
in a key management service through the NCode.Secrets product's remote key providers, whose contract leaves two choices
to the host
([NCodeGroup/Secrets ADR-1568](https://github.com/NCodeGroup/Secrets/blob/v0.1.0/docs/decisions/1568-a-remote-key-provider-is-described-by-data-and-reads-signs-and-decrypts-by-key-identifier.md)).
These forces shape them:

- **The caller names a key's group.** A provider creates each key under the `RemoteKeyCreationRequest.GroupName` its
  caller computes, the stable name that one owner's successive keys for one algorithm and key specification share
  ([NCodeGroup/Secrets ADR-1574](https://github.com/NCodeGroup/Secrets/blob/v0.1.0/docs/decisions/1574-a-remote-key-provider-names-the-keys-it-creates-under-a-prefix-the-host-configures.md)).
  Two deployments, or two owners, that share a service must never share a group.
- **A hash does not belong in an abstractions type.** `NCode.Secrets.Abstractions` holds contracts and data.
- **A configuration section is consent.** A registered provider reaches its service with the deployment's identity,
  which an operator grants by naming the service in configuration.
- **Reading a key needs no configuration.** A provider does no I/O when it is constructed, and it reads, signs with and
  decrypts with a key where the key's own identifier names it. The management console and a BFF host only read and prove
  the keys that stored secrets and key rings name
  ([ADR-1479](1479-a-protocol-clients-and-a-bffs-keys-can-be-held-in-a-key-management-service.md)).

## Decision

**NCode.Identity names the group of each key it creates in a key management service under its own `ncid-` prefix, and
its hosts decide which providers they register.**

1. **The group name is computed in `NCode.Identity.Secrets.Persistence`.** `RemoteKeyGroupName.Create` (internal)
   computes the required `RemoteKeyCreationRequest.GroupName`: `ncid-`, a constant of NCode.Identity's own, plus the hex
   of 16 bytes of SHA-256 over the deployment, owner, provider, algorithm, spec, size and curve.
2. **The hosts register the providers a section names.** Every host registers a provider only when its section exists,
   because the section is the operator's consent to reach that service with the deployment's identity. The hosts call
   one helper, `AddRemoteKeyProvidersIfConfigured` in `NCode.Identity.Secrets.RemoteKeys`, which registers AWS KMS,
   Azure Key Vault, Google Cloud KMS and the key ring of the operating system's key stores, each when its section
   exists. A console host's section names no key-creation location, such as only `TagPrefix`, so its provider reads each
   key where the key's identifier names it and creates none.

## Options considered

- **The product names the group.** Rejected: the `ncid-` prefix and the deployment and owner the name hashes are
  NCode.Identity's, and the product knows neither.
- **The OP host registers every vendor.** Rejected: the host would reach a service the operator never named with the
  deployment's identity, and a configuration section is that consent.
- **The console host registers every vendor without a section.** Rejected: the console reaches each service with its own
  identity, and a section is the operator's consent to that as much as an OP host's; one rule for every host also lets
  the hosts share one helper.
- **The chosen design:** the group name computed in `NCode.Identity.Secrets.Persistence`, and each host registering the
  providers its role needs.

## Consequences

- Every key NCode.Identity creates in a key management service is named under `ncid-`, and one owner's successive keys
  for one algorithm and key specification share one group there: they are versions of one key on Google Cloud KMS, a key
  each on AWS KMS, and on Azure Key Vault versions of one key and of the fresh keys, named after it, that follow once it
  holds its most versions or is deleted.
- Two deployments, or two owners, never share a group, because the name hashes both.
- A host reaches only the services its configuration names, and a console whose key ring names a provider needs that
  provider's section, which the host chart renders from the console's remote keys.

## References

- [ADR-1471](1471-a-tenants-signing-and-encryption-keys-can-be-held-in-a-key-management-service.md): A tenant's signing
  and encryption keys can be held in a key management service
- [ADR-1478](1478-a-background-job-destroys-the-key-management-service-keys-that-no-stored-secret-names.md): A
  background job destroys the key management service keys that no stored secret names
- [ADR-1479](1479-a-protocol-clients-and-a-bffs-keys-can-be-held-in-a-key-management-service.md): A protocol client's
  and a BFF's keys can be held in a key management service
- [NCodeGroup/Secrets ADR-1568](https://github.com/NCodeGroup/Secrets/blob/v0.1.0/docs/decisions/1568-a-remote-key-provider-is-described-by-data-and-reads-signs-and-decrypts-by-key-identifier.md)
- [NCodeGroup/Secrets ADR-1574](https://github.com/NCodeGroup/Secrets/blob/v0.1.0/docs/decisions/1574-a-remote-key-provider-names-the-keys-it-creates-under-a-prefix-the-host-configures.md)
- `NCode.Secrets.AwsKms`, `NCode.Secrets.AzureKeyVault`, `NCode.Secrets.GoogleCloudKms`, `NCode.Secrets.KeyRing` (the
  providers) and `NCode.Identity.Secrets.RemoteKeys` (the helper that registers them)
