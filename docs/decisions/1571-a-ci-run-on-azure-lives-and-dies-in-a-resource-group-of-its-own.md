# 1571. A CI run on Azure lives and dies in a resource group of its own

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

A run that needs a public OP, three or more nodes or an Azure service runs on Azure through the Visual Studio credit,
created and destroyed per run
([ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md)
decision 4). This record says how. Forces:

- **The credit is small and bounded.** It is $50 a month, a spending cap stops services when it is used, and any VM that
  runs for more than 120 hours may be suspended ([hosting analysis](../hosting-analysis.md) §8).
- **A run can stop at any step.** A lost runner runs no cleanup, so whatever a run creates must be found and removed
  without it, and the state of a run holds connection strings and keys.
- **Tags are stable.** A tag holds no timestamp, run id or commit, and `environment` is `ci` for every run
  ([ADR-1135](1135-platform-resources-carry-one-stable-tag-set-and-provenance-comes-from-attestations-and-audit-logs.md)
  decision 6).
- **The run is production-shaped.** The platform runs only the published chart and images
  ([ADR-1133](1133-the-hosted-platform-runs-only-the-published-artifacts-it-offers-self-hosters.md)), and the Kubernetes
  layer is the one production runs (ADR-1521). The chart's `azure-key-vault` provider reaches Key Vault through workload
  identity federation, which needs a service-account issuer that Microsoft Entra can read.
- **The runners have no fixed address**, and the lab and production keep their APIs closed
  ([ADR-1559](1559-the-pipeline-reaches-the-lab-clusters-api-through-an-oci-bastion-session.md),
  [ADR-1561](1561-the-pipeline-reaches-productions-lke-api-only-to-bootstrap-flux.md)).
- **Names are the platform's.** A run is served at `{run}.ci.ncodeid.net`, only the platform's OpenTofu roots write the
  platform zone, and no CI cluster holds a token that edits a zone
  ([ADR-1495](1495-the-hosted-platform-runs-customer-environments-as-tenants-on-production-under-the-ncodeid-net-platform-domain.md)).
  Let's Encrypt issues at most 50 new certificates per registered domain every 7 days, a limit the run shares with
  production; a renewal doesn't count.
- **Secrets stay out of Git, state and the cluster's configuration**: OpenTofu writes a generated secret only through a
  write-only argument and never writes a Kubernetes Secret
  ([ADR-1526](1526-the-platforms-cluster-secrets-reach-each-cluster-from-aws-parameter-store-through-external-secrets-operator.md)
  decision 3).
- **Every host names its root-key provider**, and `local` is only for `LocalDevelopment:Enabled`
  ([ADR-1370](1370-a-host-runs-the-deployment-posture-unless-configured-for-local-development-and-always-names-its-root-key-provider.md)).

## Decision

**A run applies one OpenTofu root of `NCodeGroup/identity-platform` with state under a key of its own, into one Azure
resource group named for the run, on an AKS Free-tier cluster whose API admits only the runner, with a Key Vault of the
run's own for its root key and secrets, and destroys the group when it ends; an hourly janitor deletes any run's group
older than six hours.**

1. **State.** The run's root keeps its state in the S3 backend of
   [ADR-1132](1132-platform-infrastructure-code-is-public-on-github-and-its-state-and-backups-live-in-aws.md) decision
   4, with `use_lockfile` and client-side encryption, under the key `ci/<run>/terraform.tfstate`, where `<run>` is
   `r<run id>-<run attempt>` of the GitHub Actions run. The destroy step reads the same key, and the key is deleted once
   the destroy succeeds. Nothing is kept on the runner.
2. **One resource group per run.** Every resource of the run is in `rg-ncodeid-ci-<run>`, and AKS's own node resource
   group is named `rg-ncodeid-ci-<run>-nodes`, so the run's name is in the group's name and never in a tag. The janitor,
   a scheduled workflow that runs every hour, lists the subscription's groups with their `createdTime`, which Azure
   Resource Manager returns when asked to expand it, and deletes each group whose name starts with `rg-ncodeid-ci-` and
   that is older than six hours, then deletes the state key and the DNS records of that run. Six hours is far under the
   120 hours after which an instance may be suspended. A subscription budget of $50 a month alerts
   `platform@ncodeid.com` at 50% and 80% of actual spend and at 100% of forecast spend, and the spending cap stays on.
3. **The cluster.** AKS on the Free tier, whose cluster management costs nothing, with its OIDC issuer and workload
   identity enabled: one node for a conformance run and three for a topology run, each a `Standard_B2als_v2` (x64, two
   vCPUs, 4 GiB), since the lab already runs the arm64 images. PostgreSQL runs in the cluster through CloudNativePG and
   Valkey runs in the cluster, as in the lab. The region is West Central US, or Central US when the subscription
   restricts it.
4. **Reaching the API.** The cluster's API admits only the runner: its authorized IP ranges list the runner's public
   IPv4 address as a `/32`, read when the run starts. The run installs the published chart through that API; no Flux is
   bootstrapped for a cluster that lives one run. The API closes with the run, since the cluster is destroyed with its
   group.
5. **Names and certificates.** The run's root writes `{run}.ci.ncodeid.net` and the mTLS alias
   `mtls.{run}.ci.ncodeid.net` with the scoped CI token of ADR-1495 decision 5, which the pipeline reads from Parameter
   Store as ADR-1132 decision 2 says and which never reaches the cluster. Each record's comment names the run, so the
   janitor removes the records of a group it deletes. cert-manager in the cluster obtains one Let's Encrypt certificate
   per run, naming both hosts, through HTTP-01; a run whose suite needs no publicly trusted certificate, such as a load
   test, uses Let's Encrypt's staging endpoint. Runs start from one schedule at most once a day and from manual
   dispatches in one concurrency group, so CI takes a small share of the weekly limit.
6. **Secrets.** The run's root generates the database password and the seed's client secrets as ephemeral values and
   writes them into the run's Key Vault through `value_wo`, so they are in neither plan nor state. External Secrets
   Operator in the cluster reads them through workload identity with its Azure Key Vault provider and writes the Secrets
   the chart reads. The hosted suite's API token is a vendor token in Parameter Store that only the pipeline step which
   calls the suite reads; it never enters the cluster.
7. **The root key.** The host's root key is an RSA key in the run's Key Vault, named by the chart's `azure-key-vault`
   provider and reached through workload identity. The vault has purge protection off, and the destroy purges it, so its
   name is free for the next run.

## Options considered

- **State on the runner.** Rejected: a lost runner takes the only record of what the run created, and the state holds
  secrets.
- **An expiry tag on every resource.** Rejected: a timestamp in a tag breaks ADR-1135 decision 6.
- **An index of runs in the state backend.** Rejected: it is one more thing a lost run leaves to clean up, where a
  resource group's name and creation time already say everything.
- **k3s on VMs.** Rejected: it serves no issuer Microsoft Entra can read unless set up to, and it is not the managed
  Kubernetes layer the chart is proven on.
- **Azure Database for PostgreSQL Flexible Server.** Rejected: it adds minutes to each run and a cost the credit barely
  covers, while the lab already proves the chart against PostgreSQL in the cluster.
- **Arm nodes.** Rejected: the lab runs the arm64 images, so Azure covers x64.
- **A private API behind a bastion, or no API with a Job in the cluster.** Rejected: a cluster that lives one run needs
  no more than an allow list of one address.
- **A delegated `ci` zone the run may edit.** Rejected: it gives the run a token that edits a zone, which ADR-1495 keeps
  from CI.
- **DNS-01 certificates.** Rejected: cert-manager in the cluster would need a zone token.
- **Secrets kept in the encrypted state.** Rejected: ADR-1526 keeps generated values out of state.
- **Parameter Store through External Secrets Operator.** Rejected: each run would have to federate its cluster's issuer
  with AWS for minutes of use.
- **GitHub environment secrets.** Rejected: a long-lived secret per run would outlive the run, and writing it into the
  cluster would have the pipeline write Kubernetes Secrets.
- **AWS KMS through IAM Roles Anywhere.** Rejected: each run would need a certificate of its own, where Key Vault is
  reached through the issuer the cluster already has, and the run then also exercises the Key Vault provider.
- **The `local` root-key provider.** Rejected: ADR-1370 keeps it for `LocalDevelopment:Enabled`.
- **A resource group per run on AKS Free tier with a Key Vault of its own, an allow-listed API and a janitor.** Chosen.

## Consequences

- A run that loses its runner costs at most six hours of its resources before the janitor removes them.
- Each run spends one certificate of the 50 a week the platform domain may take, unless it uses the staging endpoint.
- A run proves the `azure-key-vault` root-key provider and External Secrets Operator's Azure provider, which the lab and
  production don't use.
- The janitor needs a role that may delete resource groups of the subscription, and the runs need one that may create
  them.

## References

- [Hosting analysis](../hosting-analysis.md) §8: what fits in the credit
- [AKS pricing tiers](https://learn.microsoft.com/azure/aks/free-standard-pricing-tiers), read 2026-12-31
- [azurerm_key_vault_secret](https://search.opentofu.org/provider/hashicorp/azurerm/latest/docs/resources/key_vault_secret),
  `value_wo`, read 2026-12-31
- [Let's Encrypt rate limits](https://letsencrypt.org/docs/rate-limits/), read 2026-12-31
- Issue [#1432](https://github.com/NCodeGroup/Identity/issues/1432)
