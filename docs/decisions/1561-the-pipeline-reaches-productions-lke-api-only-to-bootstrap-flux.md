# 1561. The pipeline reaches production's LKE API only to bootstrap Flux

- **Status:** Accepted
- **Date:** 2026-12-30
- **Deciders:** NCode Group

## Context

Production runs on Akamai LKE in Washington, DC
([ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md)).
The platform's OpenTofu runs on GitHub-hosted runners, reaches each vendor through short-lived credentials and reads the
Akamai API token from Parameter Store
([ADR-1132](1132-platform-infrastructure-code-is-public-on-github-and-its-state-and-backups-live-in-aws.md)). The
platform keeps the Kubernetes API reachable only from the pipeline ([hosting analysis](../hosting-analysis.md)), and the
lab reaches its OKE API through an OCI Bastion session
([ADR-1559](1559-the-pipeline-reaches-the-lab-clusters-api-through-an-oci-bastion-session.md)). Forces:

- **LKE's API endpoint is public.** LKE offers no private API endpoint and no bastion. Its one network control is the
  control plane ACL, free on every cluster: once enabled, it denies every request to the control plane from an address
  that none of its IPv4 or IPv6 addresses and ranges holds. Enabling it cannot be undone, a change to it takes up to 20
  minutes to take effect, and the ACL that the Akamai API returns shows a change's revision ID only once that change is
  enforced.
- **GitHub-hosted runners have no fixed address.** GitHub's `actions` ranges hold thousands of CIDR blocks, change every
  week and serve other customers' workloads too, and a runner with a static address needs a paid plan (ADR-1559).
- **The kubeconfig is a standing credential.** The Akamai API returns a cluster's kubeconfig to a token with the
  `lke:read_write` scope, and its token keeps working until the kubeconfig is reset.
- **Flux pulls.** Once bootstrapped, Flux reconciles the cluster from Git and upgrades its own controllers from their
  manifests in Git, without access to the cluster's API. The cluster's secrets come from Parameter Store through
  External Secrets Operator, so the pipeline holds no credential to the API for them
  ([ADR-1526](1526-the-platforms-cluster-secrets-reach-each-cluster-from-aws-parameter-store-through-external-secrets-operator.md)).
- **A run can stop at any step.** A cancelled run skips its remaining steps, except a job or step whose condition is
  `always()`, and a run whose runner is lost runs nothing more on that runner.
- **The budget is about $100 a month all-in**, and production's $95 nearly fills it (ADR-1521).

## Decision

**Production's LKE API sits behind a control plane ACL that lists no address. Flux pulls everything the cluster runs
from Git, so only a run that bootstraps Flux reaches the API, through the ACL opened for that run's own address and
closed again when the run ends.**

1. **A closed ACL.** Each production cluster, the one that hosts paid cells included
   ([ADR-1531](1531-the-clusters-that-host-paid-cells-are-standard-lke-clusters-with-the-ha-control-plane-and-at-most-15-cells.md)),
   is created with the control plane ACL enabled, and its OpenTofu configuration lists no address in it.
2. **Pull, not push.** Flux reconciles everything in the cluster from Git, its own upgrades included, and External
   Secrets Operator writes the cluster's secrets. OpenTofu keeps nothing in the cluster beyond what Flux's bootstrap
   installs, so no routine run reaches the API.
3. **A bootstrap run.** A run that bootstraps Flux on a new cluster, or installs it again on a cluster whose Flux no
   longer reconciles, runs in the protected `production` environment. It adds its runner's public IPv4 address to the
   ACL as a `/32` with a revision ID of its own, waits until the ACL shows that revision ID, reads the kubeconfig
   through the Akamai API and bootstraps Flux.
4. **A cleanup that outlives the run.** A job of its own whose condition is `always()` then resets the kubeconfig and
   sets the ACL back to no address, so a failed or cancelled bootstrap closes both. An address that a lost runner leaves
   listed is drift, which the scheduled plan reports and the next apply removes
   ([ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md) point 3).
5. **Break-glass access** by a person, which ADR-1134 point 1 allows, goes through the same workflow with the person's
   address in place of the runner's, and the next apply removes it.
6. **The lab differs.** OKE offers a private endpoint and a bastion that LKE does not, so the lab's API is private and
   each run that needs it opens a bastion session (ADR-1559).

## Options considered

- **A public endpoint with no ACL**, protected by the kubeconfig's token and Kubernetes RBAC alone. It costs nothing and
  never waits. Rejected: every address on the internet reaches the API server's unauthenticated surface, and the
  kubeconfig's token works from anywhere until the kubeconfig is reset.
- **An ACL that lists GitHub's `actions` ranges.** Rejected: thousands of blocks that change every week, each change
  waits up to 20 minutes, and the ranges admit every other GitHub customer's jobs.
- **An ACL that every run opens for its own runner.** Rejected for routine runs: each opening and each closing waits up
  to 20 minutes, and while the ACL is open it admits an address that other GitHub customers' jobs share. Kept for the
  bootstrap run alone, which a cluster needs once.
- **A jump host with a fixed address** in the cluster's region, listed in the ACL and reached over SSH. Rejected: a
  standing server to patch, against ADR-1134 point 1, SSH open to the internet with keys to manage, and $5 a month for
  the smallest Linode on a budget that production nearly fills.
- **A runner with a fixed address.** Rejected: a larger GitHub runner needs a paid plan and bills each minute, and a
  self-hosted runner in the cluster runs in production the code that a public repository's workflows bring (ADR-1559).
- **An overlay network into the cluster**, such as a Tailscale or Cloudflare Tunnel connector in the cluster that serves
  its API. Rejected: the connector has to be installed through the API first, it fails with the cluster it would help
  repair, and it adds a service to secure.
- **LKE Enterprise.** Its control plane ACL is required and it adds a VPC for the traffic inside the cluster, but Akamai
  documents no private API endpoint for it, and it is a paid tier in limited availability through Akamai's sales team.
  Rejected.
- **Chosen:** a closed ACL, Flux pulling from Git, and the ACL opened only for a bootstrap run's own address.

## Consequences

- No routine run, and no credential the pipeline holds between bootstraps, reaches production's API. A stolen apply
  credential can open the ACL and read the kubeconfig, and then waits up to 20 minutes for the ACL to admit it.
- A bootstrap waits up to 20 minutes for the ACL to open and up to 20 more for it to close. For that time the runner's
  address, which other GitHub customers' jobs may share, reaches the API server's unauthenticated surface, while the
  kubeconfig the run read stops working once it is reset.
- Moving the cell to a cluster with the HA control plane (ADR-1521 point 2) takes one bootstrap run on the new cluster.
- Production's API access costs nothing: the ACL is free, and the bootstrap needs no server.
- The `akamai-lke` component of `NCodeGroup/identity-platform` creates each cluster with the ACL enabled and no address,
  and checks that the cluster's own components and Flux stay Ready under it; the `live` production root's workflow opens
  and closes the ACL around the bootstrap.

## References

- [ADR-1132](1132-platform-infrastructure-code-is-public-on-github-and-its-state-and-backups-live-in-aws.md): Platform
  infrastructure code is public on GitHub, and its state and backups live in AWS
- [ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md): The platform and the
  host follow written cloud-native operating principles
- [ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md):
  The hosted platform runs production on Akamai LKE in Washington, DC, and its lab on OCI OKE Basic in Phoenix
- [ADR-1526](1526-the-platforms-cluster-secrets-reach-each-cluster-from-aws-parameter-store-through-external-secrets-operator.md):
  The platform's cluster secrets reach each cluster from AWS Parameter Store through External Secrets Operator
- [ADR-1531](1531-the-clusters-that-host-paid-cells-are-standard-lke-clusters-with-the-ha-control-plane-and-at-most-15-cells.md):
  The clusters that host paid cells are standard LKE clusters with the HA control plane and at most 15 cells
- [ADR-1559](1559-the-pipeline-reaches-the-lab-clusters-api-through-an-oci-bastion-session.md): The pipeline reaches the
  lab cluster's API through an OCI Bastion session
- [Hosting analysis](../hosting-analysis.md): the security hardening that keeps the Kubernetes API reachable only from
  the pipeline
- [Control plane ACLs](https://techdocs.akamai.com/cloud-computing/docs/control-plane-acls), Akamai, read 2026-12-30
- [Update the control plane access control list](https://techdocs.akamai.com/linode-api/reference/put-lke-cluster-acl),
  Akamai, read 2026-12-30
- [Get a kubeconfig](https://techdocs.akamai.com/linode-api/reference/get-lke-cluster-kubeconfig), Akamai, read
  2026-12-30
- [Reset kubeconfig](https://techdocs.akamai.com/cloud-computing/docs/reset-kubeconfig), Akamai, read 2026-12-30
- [LKE Enterprise](https://techdocs.akamai.com/cloud-computing/docs/lke-enterprise), Akamai, read 2026-12-30
- [Flux upgrade](https://fluxcd.io/flux/installation/upgrade/), Flux, read 2026-12-30
- [Expressions: always](https://docs.github.com/en/actions/reference/workflows-and-actions/expressions#always), GitHub,
  read 2026-12-30
- [GitHub-hosted runners' IP addresses](https://docs.github.com/en/actions/reference/runners/github-hosted-runners#ip-addresses),
  GitHub, read 2026-12-30
- Issue [#1342](https://github.com/NCodeGroup/Identity/issues/1342)
