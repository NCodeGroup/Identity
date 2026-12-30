# 1560. A pod reaches AWS through web identity or IAM Roles Anywhere

- **Status:** Accepted
- **Date:** 2026-12-30
- **Deciders:** NCode Group

## Context

The host chart gives each pod that uses AWS KMS or Amazon SES one AWS identity, and mounts it only into those pods
([ADR-1485](1485-the-host-chart-enables-server-kms-vendors-and-holds-console-key-rings-under-the-consoles-identity.md)).
Web identity federation projects a service-account token that AWS STS exchanges for short-lived credentials of an IAM
role, and AWS fetches the token's issuer and its signing keys from the internet to check it. A cluster whose
service-account issuer is not public, such as OCI OKE Basic, which runs the platform's lab
([ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md)),
cannot use it, so its host could not keep its root key in AWS KMS
([ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md)).
Forces:

- **IAM Roles Anywhere trades an X.509 certificate for short-lived credentials of an IAM role.** A trust anchor names
  the CA that issues the certificate, a profile lists the roles, and the role's trust policy allows
  `rolesanywhere.amazonaws.com` to assume it. A session lasts 900 to 43,200 seconds.
- **AWS's IAM Roles Anywhere credential helper serves those credentials.** Its `serve` command answers as an
  IMDSv2-compatible instance metadata endpoint on `127.0.0.1:9911`, and it reads the certificate and key files again at
  each refresh. AWS publishes it as an official multi-architecture image that runs as a non-root user.
- **The AWS SDK for .NET reads the instance metadata endpoint last in its default credential chain**, at the address
  `AWS_EC2_METADATA_SERVICE_ENDPOINT` names, also off EC2. Its container credentials provider sends no IMDSv2 token,
  which the helper requires.
- **A native sidecar**, an init container with `restartPolicy: Always`, starts before the pod's containers and does not
  keep a Job from completing; Kubernetes enables it by default from 1.29, below the chart's minimum.
- **cert-manager renews a certificate in its Secret, in place**, and Kubernetes updates the files of a Secret volume
  that is mounted without `subPath`.

## Decision

**An AWS identity of the chart is web identity federation or IAM Roles Anywhere; with IAM Roles Anywhere, each pod that
carries the identity runs AWS's credential helper as a native sidecar, which the AWS SDK reads as its instance metadata
endpoint.**

1. **Two forms of one identity.** `aws.rolesAnywhere`, beside `aws.webIdentity`, has `trustAnchorArn`, `profileArn`,
   `roleArn`, `certificateSecret`, `sessionDurationSeconds` (3600 by default), `image` and `resources`, and the
   console's `managementConsole.aws.rolesAnywhere` has the same shape. One IAM role still serves every AWS service a pod
   calls.
2. **The pods that carry it.** A pod carries IAM Roles Anywhere where it would carry web identity: the host's Deployment
   when it uses AWS KMS or sends mail through Amazon SES, the setup, secret protection and recovery Jobs when they use
   AWS KMS, and the console's pods when a console remote key names AWS KMS. The migration Job reads no root key and
   carries no AWS identity. An identity that no pod uses renders nothing, as with web identity.
3. **The sidecar.** Such a pod runs the helper as the init container `aws-signing-helper` with `restartPolicy: Always`
   and the restricted security context of every container of the chart. It mounts `tls.crt` and `tls.key` of
   `certificateSecret` read-only, signs in the trust anchor's region, names each session after the component's full
   name, and serves on the pod's loopback. Its image is the official one, pinned by tag and by the digest of its
   multi-architecture index in the chart's `values.yaml`.
4. **The SDK reads it.** The pod's container gets `AWS_EC2_METADATA_SERVICE_ENDPOINT=http://127.0.0.1:9911/` and no AWS
   key, role ARN or projected token, so the AWS SDK's default chain reads the role's credentials from the sidecar.
5. **Renewal without a restart.** The helper reads the certificate and key at each refresh, so a certificate that
   cert-manager renews takes effect at the next refresh.
6. **Refusals.** The chart refuses an IAM Roles Anywhere identity without its trust anchor, profile, role and
   certificate Secret together, one beside a web identity role, and a profile outside the trust anchor's region. The
   schema refuses a malformed trust anchor, profile or role ARN, a session duration outside 900 to 43,200 seconds and a
   malformed image digest.

## Options considered

- **`credential_process` in an AWS configuration file.** Rejected: the SDK runs the helper inside the host's container,
  whose image does not carry it, once for each refresh.
- **The container credentials provider**, `AWS_CONTAINER_CREDENTIALS_FULL_URI` on loopback. Rejected: it sends no IMDSv2
  token, which the helper's endpoint requires.
- **The helper as a regular sidecar container.** Rejected: it keeps a Job's pod running after its command has ended, and
  it may start after the container that needs it.
- **A long-lived AWS access key in a Secret.** Rejected: it stores a credential that never expires in the cluster, which
  keyless authentication exists to avoid.
- **A public copy of the cluster's issuer.** Rejected: OKE Basic sets the issuer itself and offers no public OIDC
  discovery.
- **An image of the project's own that carries the helper.** Rejected: AWS builds and publishes the official image, and
  a copy would be one more image to build, scan and keep current.
- **Chosen:** IAM Roles Anywhere through the official helper as a native sidecar, behind the same values shape and the
  same pods as web identity.

## Consequences

- A host on a cluster whose issuer is not public keeps its root key in AWS KMS with no AWS access key stored: the pod
  holds only a short-lived certificate that cert-manager renews.
- The operator creates the trust anchor, the profile, the role, the CA and the certificate;
  `NCodeGroup/identity-platform` creates the lab's ([#177](https://github.com/NCodeGroup/Identity/issues/177)).
- Each pod that carries the identity runs one more container, which requests 10m of CPU and 32 MiB of memory by default.
- A stolen certificate and key reach the role until the certificate expires, so the certificate is short-lived and its
  key stays in the cluster.
- `ci/aws-roles-anywhere-values.yaml` and the `Host chart` workflow check a release with IAM Roles Anywhere and every
  refusal.

## References

- [ADR-1235](1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md):
  Stored secrets and grant payloads are protected by a key hierarchy under an external root key
- [ADR-1485](1485-the-host-chart-enables-server-kms-vendors-and-holds-console-key-rings-under-the-consoles-identity.md):
  The host chart enables server KMS vendors and holds console key rings under the console's identity
- [ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md):
  The hosted platform runs production on Akamai LKE in Washington, DC, and its lab on OCI OKE Basic in Phoenix
- [IAM Roles Anywhere credential helper](https://github.com/aws/rolesanywhere-credential-helper), AWS, read 2026-12-29
- [IAM Roles Anywhere trust model](https://docs.aws.amazon.com/rolesanywhere/latest/userguide/trust-model.html), AWS,
  read 2026-12-29
- [Sidecar containers](https://kubernetes.io/docs/concepts/workloads/pods/sidecar-containers/), Kubernetes, read
  2026-12-29
- `charts/ncode-identity-host`, `.github/workflows/host-chart.yml`
- Issue [#1334](https://github.com/NCodeGroup/Identity/issues/1334)
