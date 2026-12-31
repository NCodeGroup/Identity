# 1478. A background job destroys the key management service keys that no stored secret names

- **Status:** Accepted
- **Date:** 2026-12-06
- **Deciders:** NCode Group

## Context

A key that a seed, a rollover or a management create made in a key management service (KMS) can end up with no stored
secret that names it:

- **A creation that cannot be recorded.** A crashed process, or a commit that fails for another reason than a
  concurrency conflict, which may have taken effect and so destroys nothing, leaves the key in the service with no
  secret that references it.
- **A destruction that fails.** A failed destroyer call leaves the key in the service after its secret is gone.

Such a key stays in the service, billed and usable by the deployment's identity
([ADR-1471](1471-a-tenants-signing-and-encryption-keys-can-be-held-in-a-key-management-service.md)). Keys carry an
`ncid-` group name, but nothing scopes a key to one cell, and cells can share an AWS account, an Azure Key Vault or a
Google Cloud KMS key ring. A cell tags its keys with its name, and a tenant's rollover pass sees only the keys of its
own secrets, so it never finds the keys of a deleted tenant.

NCode.Secrets decides how a provider lists, retags, locates and recoverably destroys keys
([NCodeGroup/Secrets ADR-1577](https://github.com/NCodeGroup/Secrets/blob/v0.1.0/docs/decisions/1577-a-remote-key-provider-lists-only-its-configured-locations-keys-retags-a-key-by-its-identifier-and-destroys-keys-recoverably.md)),
the permissions its calls need
([NCodeGroup/Secrets ADR-1576](https://github.com/NCodeGroup/Secrets/blob/v0.1.0/docs/decisions/1576-each-remote-key-provider-creates-its-rows-keys-with-the-matching-usage-and-needs-only-the-permissions-of-its-calls.md)),
and that a provider finds a host's keys by the tag or label prefix the host configures
([NCodeGroup/Secrets ADR-1574](https://github.com/NCodeGroup/Secrets/blob/v0.1.0/docs/decisions/1574-a-remote-key-provider-names-the-keys-it-creates-under-a-prefix-the-host-configures.md)).
NCode.Identity sets that prefix to `ncode-identity` for each provider it registers, so its keys carry tags such as
`ncode-identity:deployment` and labels such as `ncode-identity-group`.

Key Vault deletes whole keys only, never one version. Its provider destroys a key by disabling the key's version, and
deletes the Key Vault key, recoverably under the vault's soft delete, once none of its versions is enabled. It creates a
group's next key under a fresh name once a key holds `MaxKeyVersions` versions, 25 by default, or is deleted
([NCodeGroup/Secrets ADR-1733](https://github.com/NCodeGroup/Secrets/tree/v2.0.1/docs/decisions)).

## Decision

**A background job lists the keys a cell created in each provider, and destroys through the one destroyer every listed
key that no stored secret names and that is older than a grace period.**

1. **One destroyer.** `IRemoteSecretDestroyer` (`DefaultRemoteSecretDestroyer`, with `DestroyAsync(removedSecrets)` and
   `DestroyKeyAsync(RemoteKeyReference)`) is the one place keys are destroyed. It skips secrets that are not `remote` or
   whose `Origin` is not `generated`, runs each provider's `DestroyKeyAsync` through `PostCommitWork.RunAsync` without a
   caller token ([ADR-1351](1351-work-that-follows-a-committed-change-runs-on-its-own-bounded-token.md)), never throws,
   and logs a removed secret's failure with its secret id and provider and an orphaned key's failure with its provider
   and KMS key id. Its callers are the seed, the rollover pass, the management key revocation, the management secret
   delete and tenant delete (after the commit and after the tenant is announced); the seed, the rollover pass, the key
   rotation, the management key revocation and management create when their change fails before its commit or loses its
   commit to a concurrency conflict, which the store reports before anything commits; the generator when anything after
   creation fails; and the sweep. Any other commit failure, a cancellation included, may follow a commit that took
   effect, so it destroys none of the keys the change generated, and the sweep destroys each one that no stored secret
   names.
2. **A cell names itself.** `SecretProtection:RemoteKeys:Deployment` (lowercase letters and digits in hyphen-separated
   groups, at most 40 characters) is the sweep tag. The Server post-configures it from `Cell:Name`, so the tag is the
   cell's name and every cell name has the tag's form
   ([ADR-1411](1411-a-platform-is-a-global-directory-over-independent-cells-and-a-cells-tenants-share-one-database.md)),
   required only when a provider that creates keys is described. It tags every created key (`ncode-identity:deployment`
   on AWS, `ncode-identity-deployment` on Azure tags and Google crypto key labels) and is hashed first into the group
   name, so cells that share an account, a vault or a key ring never share a group. A cell is one database of stored
   secrets: every replica and release that shares the database uses its name, and no other cell in the same AWS account,
   vault or key ring uses it, because each cell destroys every key of its name that its own database does not name.
3. **The store lists the stored references.** `IRemoteKeyReferenceStore.GetKeyIdPageAsync(string provider, PageRequest
   page, CancellationToken)` pages, by surrogate id, the key identifiers of every stored `remote` secret of the
   provider, for every owner.
4. **A hosted service dispatches the sweep.** `RemoteKeySweepService` (a `BackgroundService` in
   `NCode.Identity.OpenId.Core`) waits for the platform, then at start and every `SweepInterval`, on the one replica
   that claims the interval's window through NCode.Coordination's claim primitive, dispatches one
   `RemoteKeySweepJob { Provider }` per provider that creates keys through `IJobDispatcher`. The dispatch port gives
   each provider its own retries and lets a durable dispatcher run it. A failed dispatch is logged, and the rest
   continue.
5. **A job handler sweeps one provider.** `RemoteKeySweepJobHandler` lists the provider's keys created at or before now
   minus `SweepGracePeriod`, only then reads every stored reference of that provider, and destroys each listed key that
   no reference names through `IRemoteSecretDestroyer.DestroyKeyAsync(RemoteKeyReference)`. Listing before reading means
   a key recorded during the pass is never swept, and the grace period means a key whose creation is in flight is never
   swept. A failed list or read throws so the dispatcher retries, and a repeated sweep is harmless.
6. **The options.** `SecretProtection:RemoteKeys` binds strictly to `RemoteKeyOptions`.

   | Option | Default | Bounds |
   | --- | --- | --- |
   | `Deployment` | none | required with a provider that creates keys; the rule 2 format |
   | `SweepEnabled` | `true` | |
   | `SweepInterval` | one day | at least one minute, at most the timer maximum |
   | `SweepGracePeriod` | one day | between one hour and 365 days |

7. **A destruction is audited.** Each sweep destruction emits `RemoteKeyAuditEvent`: event `remote_key.destroyed`,
   category `key`, actor `system`, resource `remote_key` whose identifier is the reference text, in the control-plane
   tenant, because the KMS key identifier never reaches a tenant's audit trail
   ([ADR-1476](1476-the-management-api-creates-a-tenants-remote-key-and-binds-one-only-after-proving-it.md)). The
   details are `reason` (`orphaned`), `provider`, `key_id`, `group`, `owner`, `secret_id` and `key_created_when`.

## Options considered

- **Sweeping inside the rollover pass.** Rejected: a tenant pass never sees the keys of a deleted tenant.
- **Relying on a dedicated account, vault or key ring alone.** Rejected: shared scopes are common, and a sweep that
  trusts the scope would destroy another cell's keys.
- **Destroying without a grace period.** Rejected: it races an in-flight creation, whose key exists before its secret is
  committed.
- **Running the sweep inline in the hosted service rather than through the dispatcher.** Rejected: there would be no
  per-provider retry and no durable backend.
- **A background job through the dispatcher, with a cell tag and a grace period.** Chosen: it reclaims every orphan,
  never touches another cell's keys and never races a creation.

## Consequences

- Keys left by a crashed process, a commit that failed for another reason than a concurrency conflict or a failed
  destruction are reclaimed while they are enabled. An Azure Key Vault key whose version is disabled and whose deletion
  then fails is not listed again: it stays in the vault until a later key of its group becomes a version of it and is
  destroyed, or an operator deletes it.
- Destroying the last enabled version of an Azure Key Vault key deletes the key, so a removed or swept key leaves
  nothing to sweep, and an operator recovers it within the vault's retention period. The deployment's identity needs the
  `list` and `delete` key permissions for it; without them the key stays, its versions disabled.
- On Azure Key Vault, listing a key's versions and deleting the key are two calls, so a key that is created while a Key
  Vault key's last enabled version is destroyed can become a version of that deleted key. An operator recovers the
  deleted key within the vault's retention period.
- A cell names itself before it registers a provider that creates keys.
- Two cells that share a scope and a name sweep each other's keys, so a name is unique to its database within a scope.
- Each sweep costs list calls proportional to the keys in the scope.
- A BFF's key-ring keys are never swept
  ([ADR-1479](1479-a-protocol-clients-and-a-bffs-keys-can-be-held-in-a-key-management-service.md)).

## References

- [ADR-1471](1471-a-tenants-signing-and-encryption-keys-can-be-held-in-a-key-management-service.md): A tenant's signing
  and encryption keys can be held in a key management service
- [ADR-1474](1474-ncode-identity-names-each-remote-keys-group-under-its-own-prefix-and-each-host-registers-the-providers-its-role-needs.md):
  NCode.Identity names each remote key's group under its own prefix, and each host registers the providers its role
  needs
- [ADR-1476](1476-the-management-api-creates-a-tenants-remote-key-and-binds-one-only-after-proving-it.md): The
  management API creates a tenant's remote key and binds one only after proving it
- [ADR-1351](1351-work-that-follows-a-committed-change-runs-on-its-own-bounded-token.md): Work that follows a committed
  change runs on its own bounded token
- [ADR-1479](1479-a-protocol-clients-and-a-bffs-keys-can-be-held-in-a-key-management-service.md): A protocol client's
  and a BFF's keys can be held in a key management service
