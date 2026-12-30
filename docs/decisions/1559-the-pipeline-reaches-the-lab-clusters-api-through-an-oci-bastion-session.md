# 1559. The pipeline reaches the lab cluster's API through an OCI Bastion session

- **Status:** Accepted
- **Date:** 2026-12-30
- **Deciders:** NCode Group

## Context

The platform's OpenTofu runs on GitHub-hosted runners and reaches each vendor through short-lived credentials
([ADR-1132](1132-platform-infrastructure-code-is-public-on-github-and-its-state-and-backups-live-in-aws.md)). The lab
runs on OCI OKE Basic in Phoenix inside OCI's free allowance
([ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md)).
Installing Flux, which then reconciles the cluster from Git, needs the cluster's Kubernetes API, and the platform keeps
that API reachable only from the pipeline ([hosting analysis](../hosting-analysis.md)). Forces:

- **GitHub-hosted runners have no fixed address.** GitHub's `actions` ranges hold thousands of CIDR blocks, change every
  week and serve other customers' workloads too, and GitHub advises against allow-listing them. A runner with a static
  address is a larger runner, which needs the Team or Enterprise Cloud plan and bills each minute.
- **An OKE Basic cluster's API endpoint sits in a subnet of the cluster's VCN**, with or without a public IP, behind the
  network security groups the cluster names. Its kubeconfig signs each request with a short-lived token that
  `oci ce cluster generate-token` derives from an OCI identity, and Kubernetes RBAC authorizes the request, so a caller
  needs an OCI identity as well as a route to the endpoint.
- **OCI Bastion costs nothing.** A port-forwarding session joins one SSH public key to one private IP and port for 30 to
  180 minutes and then ends on its own, and Oracle documents such a session to a private OKE endpoint's port 6443. A
  bastion admits SSH only from the CIDR blocks it lists and holds at most 20 sessions.
- **A run can stop at any step.** A cancelled run, or one whose runner is lost, skips its cleanup, so whatever a run
  opens for itself must close without it.
- **The lab's budget is the free allowance**, whose Ampere A1 capacity the lab's two nodes already use.

## Decision

**The lab cluster's Kubernetes API endpoint is private, and each run reaches it through an OCI Bastion port-forwarding
session that it opens for itself with a key of its own and the shortest time to live.**

1. **A private endpoint.** The cluster's API endpoint has no public IP. Its network security group admits only the
   cluster's worker nodes and, on TCP port 6443, the subnet of the lab's bastion.
2. **One bastion.** A standard OCI Bastion in the lab's VCN lists `0.0.0.0/0` as its client CIDR block, because the
   runners have no fixed address. It admits only the key of a live session, and only an OCI identity allowed to manage
   bastion sessions in the lab's compartment can create one.
3. **A session for each run.** A run that needs the API generates an SSH key pair that it keeps in memory, creates a
   port-forwarding session to the endpoint's private IP and port 6443 with a time to live of 30 minutes, forwards a
   local port through it with `ssh -N -L`, and points its kubeconfig at that local port with the endpoint's private IP
   as the TLS server name. It deletes the session when it ends, and a session it leaves behind ends when its time to
   live does.
4. **One identity for both doors.** The pipeline's OCI identity, which it reaches as ADR-1132 says, may manage bastion
   sessions in the lab's compartment beside the cluster, and the same identity signs its Kubernetes requests, which RBAC
   authorizes.
5. **Flux keeps the cluster.** Once Flux runs, it reconciles the cluster from Git, so a run reaches the API only to
   bootstrap or upgrade Flux and to apply what OpenTofu keeps in the cluster.
6. **Production is decided apart.** The same answer does not fit production on Akamai LKE: LKE offers no private API
   endpoint and no bastion, and its control plane ACL, free on every cluster, takes up to 20 minutes to apply a change,
   so production's API stays closed and only a run that bootstraps Flux opens it
   ([ADR-1561](1561-the-pipeline-reaches-productions-lke-api-only-to-bootstrap-flux.md)).

## Options considered

- **A public endpoint open to any address**, protected by OCI IAM authentication and Kubernetes RBAC alone. It costs
  nothing and leaves nothing open when a run is cancelled. Rejected: every address on the internet reaches the API
  server's unauthenticated surface, and a leaked Kubernetes credential, such as a service account's token, works from
  anywhere.
- **An allow-list that a run opens for its own runner and closes again**, a rule for the runner's address in the
  endpoint's network security group. Rejected: the identity that may add the rule reaches the API anyway, so the list
  stops only callers without that identity, as the bastion does, while a cancelled run leaves its rule open until a
  sweep removes it, for an address that other GitHub customers' jobs share, and a network security group holds at most
  120 rules.
- **OCI Bastion to a private endpoint.** Chosen: the endpoint has no public address at all, a session admits one key
  that only its run holds, and its time to live closes it whether or not the run ends cleanly, at no cost.
- **A runner with a fixed address.** Rejected: GitHub's larger runners need a paid plan and bill each minute, and a
  self-hosted runner in the lab takes the A1 capacity that the free allowance gives the nodes, and for a public
  repository it runs on the platform's network the code that pull requests bring.
- **Bootstrapping Flux without the pipeline reaching the API.** Rejected: OKE Basic offers no managed add-on for Flux,
  an OCI DevOps managed build inside the VCN bills its compute for each run, and a bootstrap from a node puts
  cluster-admin rights on that node; each still needs a credential the pipeline hands over, and upgrading Flux and
  applying what OpenTofu keeps in the cluster need the API again.

## Consequences

- The lab's API has no public address, so neither an unauthenticated request nor a leaked Kubernetes credential reaches
  it from the internet: reaching it takes an OCI identity that may create bastion sessions.
- A stolen pipeline credential reaches the API as the pipeline does, while it stays valid, and OCI's audit log records
  each bastion session it creates.
- A cancelled run leaves at most one session, which ends within 30 minutes and admits only the key that the run held in
  memory.
- The lab's access costs nothing: OKE Basic's control plane, the private endpoint and the bastion are free.
- The OKE component of `NCodeGroup/identity-platform` creates the private endpoint, its network security group and the
  bastion, and the `live/lab` root's workflow opens and deletes the session around each step that reaches the API.
- Production's access to the LKE API is
  [ADR-1561](1561-the-pipeline-reaches-productions-lke-api-only-to-bootstrap-flux.md)'s: Flux pulls from Git, and the
  control plane ACL opens only for a run that bootstraps Flux.

## References

- [ADR-1132](1132-platform-infrastructure-code-is-public-on-github-and-its-state-and-backups-live-in-aws.md): Platform
  infrastructure code is public on GitHub, and its state and backups live in AWS
- [ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md):
  The hosted platform runs production on Akamai LKE in Washington, DC, and its lab on OCI OKE Basic in Phoenix
- [ADR-1561](1561-the-pipeline-reaches-productions-lke-api-only-to-bootstrap-flux.md): The pipeline reaches production's
  LKE API only to bootstrap Flux
- [Hosting analysis](../hosting-analysis.md): the security hardening that keeps the Kubernetes API reachable only from
  the pipeline
- [Accessing a cluster's private Kubernetes API endpoint through a bastion](https://docs.oracle.com/en-us/iaas/Content/ContEng/Tasks/contengsettingupbastion.htm),
  Oracle, read 2026-12-29
- [OCI Bastion overview](https://docs.oracle.com/en-us/iaas/Content/Bastion/Concepts/bastionoverview.htm), Oracle, read
  2026-12-29
- [OKE cluster endpoints and Basic clusters](https://docs.oracle.com/en-us/iaas/Content/ContEng/Concepts/contengclustersnodes.htm),
  Oracle, read 2026-12-29
- [GitHub-hosted runners' IP addresses](https://docs.github.com/en/actions/reference/runners/github-hosted-runners#ip-addresses),
  GitHub, read 2026-12-29
- [Control plane ACLs](https://techdocs.akamai.com/cloud-computing/docs/control-plane-acls), Akamai, read 2026-12-29
- Issue [#1331](https://github.com/NCodeGroup/Identity/issues/1331)
