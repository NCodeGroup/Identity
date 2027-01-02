# 1569. Each cluster admits only signed images from the platform's registry

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

Every workload image the platform runs is built in GitHub Actions, signed keyless with Sigstore and referenced by
digest, and each cluster admits only signed images from the platform's registry
([ADR-1135](1135-platform-resources-carry-one-stable-tag-set-and-provenance-comes-from-attestations-and-audit-logs.md)
decision 7). The host, console and directory images are signed with Cosign by `.github/workflows/publish-image.yml` at a
release tag, under the identity
`https://github.com/NCodeGroup/Identity/.github/workflows/publish-image.yml@refs/tags/<tag>`
([ADR-1505](1505-every-release-publishes-the-host-console-and-directory-images-the-charts-and-the-openapi-document-at-its-version.md)
decision 2). Cosign, which that workflow pins, writes each signature by default as a Sigstore bundle stored as an OCI
referring artifact. Flux verifies the artifacts it applies
([#1428](https://github.com/NCodeGroup/Identity/issues/1428)), but a pod names its own images, and an operator, a Job or
a manifest applied outside Flux creates pods whose images Flux never fetches. The rule needs a check at admission, where
the API server creates each pod and workload. Forces:

- **Memory is what production runs out of first.** Production runs on four Linode 2 GB nodes and, with one node lost,
  has about 4–4.5 GB left for workloads that need about 4 GB; the lab runs on two Ampere A1 nodes of 6 GB each; the
  platform's budget is about $100 a month
  ([ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md),
  [hosting analysis](../hosting-analysis.md#capacity-of-the-launch-cluster)).
- **An admission policy is cluster-wide.** Every cell on a cluster shares its admission policies, and a mistake in one
  is part of the cluster's shared blast radius
  ([hosting analysis](../hosting-analysis.md#what-a-dedicated-cell-on-a-shared-cluster-isolates-and-shares)). A check
  that fails closed can also refuse the components that would repair it.
- **The clusters run third-party images.** cert-manager, Traefik, Valkey, CloudNativePG and the PostgreSQL images it
  starts, External Secrets Operator, Flux and Grafana Alloy come from their publishers' registries, each signed, or not,
  under an identity and in a format its publisher chooses.
- **The platform supports only what it runs.** A component is supported while the platform runs it
  ([ADR-1133](1133-the-hosted-platform-runs-only-the-published-artifacts-it-offers-self-hosters.md) decision 6), and
  every service runs at least two replicas spread across nodes
  ([ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md) point 5).

## Decision

**Kyverno verifies, when a pod or a workload is admitted, that each image it names is signed keyless by the workflow
that put it in the platform's registry. Third-party images reach that registry through a mirror that signs them, the API
server refuses every other registry, the check fails closed, and it covers every namespace but three.**

1. **Kyverno checks the signatures.** Each cluster runs Kyverno's admission controller alone: two replicas spread across
   nodes, with a PodDisruptionBudget and a priority class above the workloads', and requests and limits measured on the
   lab (ADR-1134 point 11). Its background, cleanup and reports controllers are off, since no policy here generates
   resources, mutates existing ones, cleans up or reports. The policies are ImageValidatingPolicy resources, Kyverno's
   v1 type for image signatures, and match each Pod and each object that carries a pod template, so a Deployment whose
   image fails is refused when it is applied, not when its pods start. A policy resolves a tag to its digest and admits
   the object with the digest it verified. Kyverno runs no other policy: another admission rule is a Kubernetes
   ValidatingAdmissionPolicy, which the API server evaluates itself, or a decision record of its own.
2. **The API server admits one registry.** A ValidatingAdmissionPolicy refuses a pod or a workload in any namespace but
   `kube-system` when an image of one of its containers, init containers or ephemeral containers is outside
   `ghcr.io/ncodegroup/`. The API server evaluates it in process, so the rule holds while Kyverno is down and in the
   namespaces the signature check leaves out (point 5).
3. **The platform's own images.** `ghcr.io/ncodegroup/ncode-identity-host`,
   `ghcr.io/ncodegroup/ncode-identity-management-console` and `ghcr.io/ncodegroup/ncode-identity-directory` are admitted
   only with a keyless signature whose issuer is `https://token.actions.githubusercontent.com` and whose subject matches
   `^https://github\.com/NCodeGroup/Identity/\.github/workflows/publish-image\.yml@refs/tags/v[0-9]+\.[0-9]+\.[0-9]+$`.
4. **Third-party images are mirrored and signed.** Every third-party image a cluster runs, a component's own and each
   one an operator starts, such as CloudNativePG's PostgreSQL images, is copied with its publisher's digest to
   `ghcr.io/ncodegroup/mirror/<registry>/<repository>` by `.github/workflows/mirror-images.yml` in
   `NCodeGroup/identity-platform`. The workflow runs on `main`, from a reviewed list of digests that Renovate proposes.
   Before it copies an image, it verifies the publisher's own signature wherever the publisher signs and scans the image
   with Grype, as `publish-image.yml` scans the platform's own; then it signs the copy keyless. A mirrored image may
   carry reviewed, per-entry accepted vulnerability IDs, each with a reason; any other fixed high or critical finding
   fails the scan. The mirror's packages are public, so every node pulls them without a credential. A mirrored image is
   admitted only with a keyless signature whose issuer is `https://token.actions.githubusercontent.com` and whose
   subject is `https://github.com/NCodeGroup/identity-platform/.github/workflows/mirror-images.yml@refs/heads/main`.
   Each policy matches only its own images, so the mirror's identity admits no image under the platform's own names and
   the publishing workflow's admits none under `mirror/`. Every other image is refused.
5. **Where it applies.** The signature check covers every namespace but three: `kube-system`, where the cluster's vendor
   installs and upgrades the cluster's own add-ons, such as the CNI and CoreDNS; `kyverno`, where the check runs; and
   `flux-system`, where Flux runs. The policies select namespaces by the `kubernetes.io/metadata.name` label, which the
   API server sets on every namespace and no one can change, so a namespace is covered from the moment it is created and
   no label opts it out. Kyverno's and Flux's own images come from the mirror all the same, as point 2 requires.
6. **It fails closed.** Kyverno's webhooks refuse an object whenever a verification doesn't complete: Kyverno is down or
   times out, or it can't read the signature from the registry or Sigstore's trust root. Running pods keep running,
   since admission checks only what is created or changed, and a container that restarts in its pod passes no admission.
   A pod rescheduled while the registry is unreachable is refused, as its image pull would fail on a node that doesn't
   hold the image.
7. **Recovery.** Kyverno and Flux start whatever the check refuses, because their namespaces are outside it, and a fix
   to a policy or an identity lands as a commit that Flux applies. When Flux no longer reconciles, the bootstrap run
   installs it again ([ADR-1561](1561-the-pipeline-reaches-productions-lke-api-only-to-bootstrap-flux.md) decision 3; in
   the lab through an OCI Bastion session,
   [ADR-1559](1559-the-pipeline-reaches-the-lab-clusters-api-through-an-oci-bastion-session.md)). As a last resort,
   break-glass access (ADR-1561 decision 5) suspends the Flux Kustomization that applies the ImageValidatingPolicy
   resources and deletes them, which leaves the registry rule alone in force; resuming the Kustomization restores them.
8. **Where it lives.** The check is a cloud-neutral in-cluster component under `kubernetes/components/` in
   `NCodeGroup/identity-platform`, supported because the platform runs it (ADR-1133 decision 6). The registry prefix and
   each signer's identity are its inputs, set in `clusters/` (ADR-1133 decision 5). Every cluster the platform runs, the
   lab, production and each cluster that hosts paid cells, runs it.

## Options considered

The mechanism:

- **Kyverno.** ImageValidatingPolicy is stable in Kyverno's v1 API, Kyverno 1.17 added support for Cosign v3, and
  Kyverno releases steadily, v1.20.0 on 2026-11-12. Its chart requests 128 Mi for each admission controller replica, so
  two replicas request 256 Mi, and the three other controllers it turns off request 64 Mi each. It is a general policy
  engine, which point 1 narrows to image signatures. Chosen.
- **Sigstore's policy-controller.** Built for Sigstore signatures alone, and its chart requests the same 128 Mi for each
  replica. Rejected: its ClusterImagePolicy is a `v1beta1` resource, its documentation calls it still under active
  development and describes the bundle format, in which Cosign writes signatures by default, as supported for
  attestations, and its newest release is v0.15.1, from 2026-03-26.
- **Ratify behind Gatekeeper.** Rejected: Gatekeeper's chart runs three controller replicas and an audit pod that
  request 512 Mi each, and Ratify's chart requests 512 Mi and 600m of CPU, about 2.5 GiB in all, more than a production
  node holds.
- **Checking only what Flux applies.** Flux verifies the charts and artifacts it fetches (#1428), not the images the
  pods it creates name, nor the pods an operator or a Job starts. Rejected as the admission check; it stays the check of
  what Flux applies.

The third-party images:

- **Mirrored and signed in the platform's registry.** One registry and two identities answer for every image, no pod
  start waits on a registry the platform doesn't use, and a publisher that changes how it signs changes the mirror
  workflow, never the admission policy. Chosen.
- **Their publishers' own signatures.** Rejected: the admission policy would hold one identity and format for each
  publisher and break when a publisher changes its release workflow, an image whose publisher doesn't sign would go
  unchecked, and pods would pull from several registries, each with its own limits and outages. The mirror verifies
  these signatures where they exist, before it copies.
- **Exempting them by name.** Rejected: it admits code that nothing verified, which ADR-1135 decision 7 rules out.

The failure behavior and the scope:

- **Failing open** (`failurePolicy: Ignore`). Rejected: a verifier that is down, or is taken down, admits every image.
- **A namespace label that opts in.** Rejected: a namespace created without it is unchecked.
- **Leaving no namespace out.** Rejected: Kyverno would verify its own replicas before they could start, and Flux
  couldn't start to apply the fix to a policy that refuses it.

## Consequences

- An image runs in a covered namespace only when the workflow that put it in the platform's registry signed its digest,
  and an image from another registry runs only in `kube-system`.
- Kyverno's two replicas request about 256 Mi on production, whose workloads already need about 4 GB of the 4–4.5 GB
  left with a node lost; the [hosting analysis](../hosting-analysis.md#3-compute-sizing) counts them.
- A third-party version reaches a cluster only through a reviewed change to the mirror's list, which Renovate proposes.
- While GHCR is unreachable, no new pod starts in a covered namespace.
- Kyverno's and Flux's own images are verified when they are mirrored, not when they are admitted.
- `NCodeGroup/identity-platform` builds the component and its policies
  ([#1429](https://github.com/NCodeGroup/Identity/issues/1429)), and the mirror workflow and its list.

## References

- [ADR-1133](1133-the-hosted-platform-runs-only-the-published-artifacts-it-offers-self-hosters.md): The hosted platform
  runs only the published artifacts it offers self-hosters
- [ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md): The platform and the
  host follow written cloud-native operating principles
- [ADR-1135](1135-platform-resources-carry-one-stable-tag-set-and-provenance-comes-from-attestations-and-audit-logs.md):
  Platform resources carry one stable tag set, and provenance comes from attestations and audit logs
- [ADR-1505](1505-every-release-publishes-the-host-console-and-directory-images-the-charts-and-the-openapi-document-at-its-version.md):
  Every release publishes the host, console and directory images, the charts and the OpenAPI document at its version
- [ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md):
  The hosted platform runs production on Akamai LKE in Washington, DC, and its lab on OCI OKE Basic in Phoenix
- [ADR-1559](1559-the-pipeline-reaches-the-lab-clusters-api-through-an-oci-bastion-session.md): The pipeline reaches the
  lab cluster's API through an OCI Bastion session
- [ADR-1561](1561-the-pipeline-reaches-productions-lke-api-only-to-bootstrap-flux.md): The pipeline reaches production's
  LKE API only to bootstrap Flux
- [Hosting analysis](../hosting-analysis.md): the sizing of production and the blast radius of a shared cluster
- [ImageValidatingPolicy](https://kyverno.io/docs/policy-types/image-validating-policy/), Kyverno, read 2026-12-31
- [Announcing Kyverno 1.17](https://www.cncf.io/blog/2026/02/18/announcing-kyverno-1-17/), CNCF, read 2026-12-31
- [Kyverno releases](https://github.com/kyverno/kyverno/releases), read 2026-12-31
- [Kyverno chart values](https://github.com/kyverno/kyverno/blob/main/charts/kyverno/values.yaml), read 2026-12-31
- [Policy Controller](https://docs.sigstore.dev/policy-controller/overview/), Sigstore, read 2026-12-31
- [policy-controller releases](https://github.com/sigstore/policy-controller/releases), read 2026-12-31
- [policy-controller chart values](https://github.com/sigstore/helm-charts/blob/main/charts/policy-controller/values.yaml),
  read 2026-12-31
- [Gatekeeper chart values](https://github.com/open-policy-agent/gatekeeper/blob/master/charts/gatekeeper/values.yaml),
  read 2026-12-31
- [Ratify chart values](https://github.com/notaryproject/ratify/blob/dev/charts/ratify/values.yaml), read 2026-12-31
- [Cosign v3.0.0 changelog](https://github.com/sigstore/cosign/blob/main/CHANGELOG.md#v300), read 2026-12-31
- [Validating Admission Policy](https://kubernetes.io/docs/reference/access-authn-authz/validating-admission-policy/),
  Kubernetes, read 2026-12-31
- [kubernetes.io/metadata.name](https://kubernetes.io/docs/reference/labels-annotations-taints/#kubernetes-io-metadata-name),
  Kubernetes, read 2026-12-31
- Issues [#1420](https://github.com/NCodeGroup/Identity/issues/1420),
  [#1428](https://github.com/NCodeGroup/Identity/issues/1428) and
  [#1429](https://github.com/NCodeGroup/Identity/issues/1429)
