# 1557. The hosted platform keeps backups for at most 14 days

- **Status:** Accepted
- **Date:** 2026-12-28
- **Deciders:** NCode Group

## Context

Deleting a tenant crypto-shreds it: its master keys are deleted, so every value they protected becomes unreadable
wherever a copy survives in the live database
([ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md)). A
backup taken before the deletion still holds the tenant's wrapped master keys, so whoever holds that backup and the root
key can read the tenant's values until the backup expires. The hosted platform's customers need to know how long that
is, and the platform's data residency statement ([#859](https://github.com/NCodeGroup/Identity/issues/859)) quotes it.
Forces:

- **The platform keeps two kinds of backup.** The managed PostgreSQL keeps daily backups and point-in-time recovery, and
  a nightly `pg_dump`, encrypted client-side with `age`, goes to an S3 bucket with Object Lock in compliance mode
  ([ADR-1132](1132-platform-infrastructure-code-is-public-on-github-and-its-state-and-backups-live-in-aws.md)).
- **Akamai's managed PostgreSQL keeps its daily backups for 14 days,** with point-in-time recovery for each of those
  days, and offers no other retention
  ([ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md)).
- **Object Lock in compliance mode can't be shortened.** No user, the account's root user included, deletes a locked
  copy or shortens its retention before it ends, so the retention a copy is written with is its bound.
- **A backup is the whole database's.** A cell's tenants share one database
  ([ADR-1411](1411-a-platform-is-a-global-directory-over-independent-cells-and-a-cells-tenants-share-one-database.md)),
  and a root key version wraps the master keys of every tenant that holds no root key of its own.

## Decision

**The hosted platform keeps every database backup for at most 14 days, so a deleted tenant's data stays recoverable from
a backup, with the root key, for at most 14 days; no rewrap or destruction of a root key reaches the backups.**

1. **One bound for every backup.** The managed PostgreSQL keeps its daily backups and point-in-time recovery for 14
   days. The nightly encrypted dump is kept as 14 daily copies, each written with an Object Lock retention of 14 days in
   compliance mode, and a lifecycle rule deletes each copy once its retention ends. No monthly, archive or other
   longer-lived copy is kept.
2. **The bound is what the platform states.** The data processing agreement, the residency statement and the capability
   page say that a deleted tenant stays recoverable from backups for at most 14 days.
3. **No key path reaches the backups.** The root key is never rewrapped or destroyed to make a backup unreadable. A root
   key version wraps the master keys of every tenant a backup of its age holds, so destroying it would make those
   backups unrestorable for every tenant, which costs more than it protects while the 14-day bound caps the exposure. A
   tenant that wraps its master keys under a root key of its own makes the values written under that key unreadable in
   every backup by revoking or destroying it
   ([ADR-1414](1414-a-tenant-can-wrap-its-master-keys-under-a-root-key-it-controls.md)).
4. **A self-hosted deployment sets its own bound.** Its bound is the backup retention its operator configures.

## Options considered

- **30 days.** Rejected: Akamai's managed PostgreSQL keeps its backups for 14 days and offers no longer retention, so
  the bound takes the managed database's retention and the dump matches it, and both kinds of backup end together.
- **Monthly copies kept for a year.** Rejected: a deleted tenant would stay recoverable for 13 months, and the audit
  records a backup holds would outlive their 90-day retention by as long
  ([ADR-1527](1527-the-hosted-platform-keeps-audit-records-for-90-days-and-a-customer-exports-them-through-the-management-api.md)).
- **Destroying or rewrapping a root key version to reach the backups.** Rejected, as decision 3 explains.
- **A backup per tenant, deleted with the tenant.** Rejected: a cell's tenants share one database, so a backup is the
  whole database's.
- **Chosen:** every backup kept for at most 14 days, stated as the bound on a deleted tenant's recovery.

## Consequences

- A deleted tenant's data can't be recovered from any backup more than 14 days after its deletion.
- A restore reaches back at most 14 days; damage found later than that is repaired in the live database.
- The dump's bucket holds at most 14 copies, so its storage stays flat as the platform ages.
- `NCodeGroup/identity-platform` sets the bucket's Object Lock retention and its lifecycle rule to 14 days.
- Smell: a backup, snapshot, export or archive copy of a cell's database kept longer than 14 days.

## References

- [ADR-1132](1132-platform-infrastructure-code-is-public-on-github-and-its-state-and-backups-live-in-aws.md): Platform
  infrastructure code is public on GitHub, and its state and backups live in AWS
- [ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md):
  Stored secrets and grant payloads are protected by a key hierarchy under an external root key
- [ADR-1411](1411-a-platform-is-a-global-directory-over-independent-cells-and-a-cells-tenants-share-one-database.md): A
  platform is a global directory over independent cells, and a cell's tenants share one database
- [ADR-1414](1414-a-tenant-can-wrap-its-master-keys-under-a-root-key-it-controls.md): A tenant can wrap its master keys
  under a root key it controls
- [ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md):
  The hosted platform runs production on Akamai LKE in Washington, DC, and its lab on OCI OKE Basic in Phoenix
- [ADR-1527](1527-the-hosted-platform-keeps-audit-records-for-90-days-and-a-customer-exports-them-through-the-management-api.md):
  The hosted platform keeps audit records for 90 days, and a customer exports them through the management API
- [Secrets and the key hierarchy](https://identity.ncode.io/concepts/secrets-and-keys/#limits-and-roadmap): the limit
  this bound states.
- [Hosting analysis](../hosting-analysis.md): backups and disaster recovery.
- Issues [#859](https://github.com/NCodeGroup/Identity/issues/859) and
  [#878](https://github.com/NCodeGroup/Identity/issues/878).
- Akamai: [Managed database clusters](https://techdocs.akamai.com/cloud-computing/docs/aiven-database-clusters), daily
  backups retained for 14 days.
