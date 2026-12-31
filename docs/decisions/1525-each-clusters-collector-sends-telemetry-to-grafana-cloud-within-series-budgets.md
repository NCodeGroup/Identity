# 1525. Each cluster's collector sends telemetry to Grafana Cloud within series budgets

- **Status:** Accepted
- **Date:** 2026-12-31
- **Deciders:** NCode Group

## Context

The hosted platform's clusters and cells send their telemetry to Grafana Cloud
([hosting analysis](../hosting-analysis.md) §10). Each cell's host and directory export their metrics over OTLP to the
endpoint their chart's `telemetry.otlpEndpoint` names, and every pod writes its logs to standard output, the hosts' as
one-line JSON
([ADR-1248](1248-the-host-console-and-directory-images-are-chiseled-non-root-multi-arch-digest-pinned-and-log-one-line-json.md)).
What a plan costs follows the number of active series, so the number each cluster and cell sends needs a bound. Forces:

- **The plans' allowances.** Grafana Cloud Free allows 10,000 active series, 50 GB of logs and 50 GB of traces, kept 14
  days. Pro is $19 a month with those allowances included, then $6.50 per 1,000 series, and keeps metrics 13 months and
  logs and traces 30 days (grafana.com/pricing, captured 2026-11-22). A native histogram's buckets count 0.25 series
  each.
- **The plans' stacks.** A Free account holds one stack, and a paid month-to-month account up to three (Grafana Cloud's
  Plans and stack tiers, read 2026-12-31). A stack's region can't be changed once the stack exists.
- **Every cluster emits infrastructure series** (kubelet, cAdvisor, kube-state-metrics, the node exporter, CoreDNS,
  Flux, cert-manager), **and every cell emits its host's** (`http.server.request.duration` per route, method and status,
  the runtime, Kestrel and the family's meters), its Valkey's and its Traefik's. A per-pod label multiplies them by the
  replicas.
- **Bounded attribute values are not a bounded series count.**
  [ADR-1197](1197-telemetry-has-one-owner-per-signal-bounded-attributes-and-spans-that-mirror-their-histograms.md)
  bounds the values an attribute takes, not how many series a cell sends.
- **A paid plan's monthly SLA report needs more than 14 days of metrics.**
- **A cell's telemetry stays in its region**
  ([ADR-1495](1495-the-hosted-platform-runs-customer-environments-as-tenants-on-production-under-the-ncodeid-net-platform-domain.md)).
- **Keeping every trace that holds an error is decided once the trace ends,** so every span of a trace has to reach the
  one sampler that decides it.
- **The clusters are small.** Production runs four 2 GB nodes in Washington, DC, and the lab two 6 GB nodes in Phoenix
  ([ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md));
  with one of production's nodes down, its workloads have about 4 GB (hosting analysis §3).
- **The platform's vendor tokens come from one root.** The owner applies `live/bootstrap` in
  `NCodeGroup/identity-platform` by hand with short-lived credentials, and it writes the scoped tokens the platform uses
  to Parameter Store
  ([ADR-1132](1132-platform-infrastructure-code-is-public-on-github-and-its-state-and-backups-live-in-aws.md)), from
  which each cluster's External Secrets Operator reads a cluster-wide secret
  ([ADR-1526](1526-the-platforms-cluster-secrets-reach-each-cluster-from-aws-parameter-store-through-external-secrets-operator.md)).
- **The account is the landing zone's.** NCode Group's Grafana Cloud account, its owners, its administrators, their
  sign-in and its budget belong to NCode Group's landing zone
  ([NCodeGroup/landing-zone ADR-1000](https://github.com/NCodeGroup/landing-zone/blob/main/docs/decisions/1000-the-landing-zone-covers-every-vendor.md)),
  and the platform builds inside it.

## Decision

**Each cluster runs a collector, Grafana Alloy through Grafana's Kubernetes monitoring chart, that sends the cluster's
and its cells' telemetry to the platform's Grafana Cloud stack within 1,500 active series per cluster and 2,000 per
cell; `live/bootstrap` creates the stack and one write-only token per cluster, and the platform runs on Grafana Cloud
Free while only the developer plan runs and moves to Pro before the first paid plan is sold.**

1. **The budgets.** A cluster's 1,500 series cover the node, kubelet, kube-state-metrics, CoreDNS, Flux, cert-manager
   and the shared Traefik. A cell's 2,000 cover its identity server, console, directory where it runs, Valkey and its
   own Traefik.
2. **The collector enforces them.** It sends only an allow-list of metric names per budget unit, aggregates histograms
   across a cell's pods so `pod` and `instance` leave them, and drops any label outside the allow-list. A metric enters
   the allow-list once Grafana Cloud's cardinality management shows it fits its unit's budget.
3. **Alerts.** The account's active series at 80% of the plan's included 10,000, and each cell's series (by `cell.name`)
   at its budget.
4. **Free, then Pro.** Free carries the lab cluster and cell and the production cluster and shared cell: 7,000 series.
   Pro starts before the first paid plan, because monthly SLA reports need 13 months of metrics. On Pro each further
   cell costs at most $13 a month and each dedicated cluster at most $9.75, which their plans' prices cover.
5. **The stack.** One stack, in Grafana Cloud's AWS `us-east-2` region (US East, Ohio), holds the lab's and production's
   telemetry, which the `cluster` label tells apart. It is the AWS region of production's keys and mail, chosen for its
   record of incidents
   ([ADR-1530](1530-cells-on-aws-run-on-eks-from-the-published-chart-across-three-zones-with-spot-above-an-on-demand-floor.md)
   decision 7), and its distance from Washington, DC adds a few milliseconds to a push that no request waits on. Cells
   in a region outside the US send to a stack of their own in their region, which Pro allows, with its own allowance.
6. **The stack as code.** `live/bootstrap` creates the stack with the `grafana/grafana` provider, with delete protection
   on. For each cluster it creates one access policy, whose realm is the stack and whose only scopes are
   `metrics:write`, `logs:write` and `traces:write`, and one token of it. A token expires 120 days after it is created,
   and the root's run at least every 90 days replaces it, as it replaces the CI's Cloudflare tokens. The root writes
   each token as a Parameter Store `SecureString` under its cluster's prefix (ADR-1526 decision 1), which only that
   cluster's External Secrets role reads. The stack's endpoints and instance IDs are identifiers, which each cluster's
   configuration under `clusters/` names.
7. **The bootstrap token.** The provider signs in with a token of the access policy `identity-platform-bootstrap`, which
   the owner creates once in the account's organization. Its realm is the organization, its only scopes are
   `stacks:read`, `stacks:write`, `stacks:delete`, `accesspolicies:read`, `accesspolicies:write` and
   `accesspolicies:delete`, and it admits only the owner's IP addresses. On the day of each run the owner makes a token
   of it that expires the next day and holds it only in the shell that applies the root, and deletes it once the run
   ends, so the policy holds no token between runs. The [bootstrap runbook](../platform-bootstrap.md) numbers these
   steps.
8. **The collector.** A Kustomize component, `kubernetes/components/k8s-monitoring` in `NCodeGroup/identity-platform`,
   installs the chart through a Flux `HelmRelease`, and the lab's and production's stacks include it. The chart and
   every image it runs, the Alloy operator's, Alloy's, kube-state-metrics' and the node exporter's, come from the
   platform's signed mirror ([ADR-1569](1569-each-cluster-admits-only-signed-images-from-the-platforms-registry.md)
   decision 4). One Alloy collector, a Deployment of one replica, scrapes the cluster's and its cells' metrics, reads
   the pods' logs and the cluster's events through the Kubernetes API, and receives the cells' OTLP. Each Alloy pod
   starts at the chart's `small` sizing, requests of 100m CPU and 128 MiB and a limit of 512 MiB, and takes the requests
   and limits measured on the lab before production runs it
   ([ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md) point 11). The
   collector reads its token through an `ExternalSecret` (ADR-1526).
9. **How the cells reach it.** Each cell's release sets `telemetry.otlpEndpoint` to the collector's OTLP gRPC receiver
   on port 4317 in the cluster, the protocol the hosts' OTLP exporter speaks by default. The hop stays inside the
   cluster without TLS: a NetworkPolicy admits port 4317 only from the cells' namespaces, which each cluster's
   configuration names by their `kubernetes.io/metadata.name` label, and each cell's namespace admits egress to it. The
   collector sends to Grafana Cloud over TLS.
10. **Trace sampling.** The chart's tail-sampling tier keeps every trace whose status is an error and 10% of the rest.
    The collector's load-balancing exporter routes each span by its trace ID to a sampler, a StatefulSet of one replica,
    so every span of a trace reaches the sampler that decides it, 15 seconds after the trace's first span. More samplers
    share the trace IDs among them with no change to the cells.
11. **Logs.** The collector keeps the pod logs of every namespace at Information and above, every audit entry among
    them: the category `NCode.Identity.Audit` logs each record at the level its severity names
    ([ADR-1527](1527-the-hosted-platform-keeps-audit-records-for-90-days-and-a-customer-exports-them-through-the-management-api.md)).
    It drops Debug and Trace entries, keeps the cluster's Warning events and drops its Normal ones, and reads no node or
    journal log. Logs and sampled traces stay within the included 50 GB each.

## Options considered

- **Staying on Free with smaller budgets.** Rejected: 14 days of metrics can't support a monthly SLA report, and the
  allowance caps the fleet at a few cells.
- **Self-hosting Mimir, Loki and Tempo.** Rejected: they are stateful systems to run and back up beside the cells they
  watch, against [ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md).
- **Adaptive Metrics alone.** Rejected as the only control: it aggregates after ingestion, so the budget must hold at
  the collector.
- **Another vendor priced per host.** Rejected: it costs more than Pro at this size and is a further subprocessor.
- **A stack in AWS `us-east-1` (US East, Virginia).** The nearest region to production, by a few milliseconds no request
  waits on. Rejected: it sets the platform's telemetry apart from the region ADR-1530 chose for its record of incidents.
- **Creating the stack and its tokens by hand in the portal.** Rejected: a token nobody rotates, and a stack whose shape
  no review sees. The root that makes the platform's other vendor tokens makes these.
- **One token for every cluster.** Rejected: a token leaked from one cluster would write into every cluster's telemetry,
  and revoking it would silence them all.
- **TLS on the hop from the cells to the collector.** Rejected: the chart's receiver offers no TLS setting, so it would
  take a hand-written Alloy configuration and a CA in every cell pod, for a hop that never leaves the cluster, carries
  attributes ADR-1197 bounds and holds no secret.
- **One receiver replica that samples in place.** It keeps a trace's spans together too, but the chart's tail sampling
  always runs its own sampler tier, and scaling the receiver would split traces. Rejected for the chart's tier, which
  scales without splitting them.
- **A collector on every node reading log files.** Rejected while the clusters are small: a DaemonSet costs memory on
  each of production's 2 GB nodes, and the Kubernetes API carries the platform's log volume.
- **Chosen:** a series budget per cluster and cell, enforced by one collector per cluster that the platform's repository
  deploys, on one stack that `live/bootstrap` creates with a write-only token per cluster, on Free and then Pro.

## Consequences

- The developer plan's telemetry costs nothing.
- Pro adds $19 a month and per-cell usage from the first paid plan.
- Adding a metric is a cardinality decision.
- A cluster's telemetry stops when its token expires, so the root's 90-day run is what keeps it flowing.
- While its one collector restarts, a cluster's telemetry has a gap.
- The collector's configuration is the `k8s-monitoring` component in `NCodeGroup/identity-platform`
  ([#1479](https://github.com/NCodeGroup/Identity/issues/1479)), which the fleet tooling of
  [#845](https://github.com/NCodeGroup/Identity/issues/845) deploys to each cluster it creates.

## References

- [Hosting analysis](../hosting-analysis.md): §10, the pre-launch considerations.
- [Platform bootstrap runbook](../platform-bootstrap.md): the Grafana Cloud steps no API does.
- [ADR-1132](1132-platform-infrastructure-code-is-public-on-github-and-its-state-and-backups-live-in-aws.md): the
  bootstrap root and its vendor tokens.
- [ADR-1134](1134-the-platform-and-the-host-follow-written-cloud-native-operating-principles.md): the operating
  principles.
- [ADR-1197](1197-telemetry-has-one-owner-per-signal-bounded-attributes-and-spans-that-mirror-their-histograms.md): the
  telemetry owners and the bounded attributes.
- [ADR-1248](1248-the-host-console-and-directory-images-are-chiseled-non-root-multi-arch-digest-pinned-and-log-one-line-json.md):
  the images' one-line JSON logs.
- [ADR-1495](1495-the-hosted-platform-runs-customer-environments-as-tenants-on-production-under-the-ncodeid-net-platform-domain.md):
  the platform's regions.
- [ADR-1521](1521-the-hosted-platform-runs-production-on-akamai-lke-in-washington-dc-and-its-lab-on-oci-oke-basic-in-phoenix.md):
  the platform's clusters.
- [ADR-1523](1523-a-replica-sheds-a-tenants-protocol-requests-once-its-in-flight-requests-fill-the-tenants-share-of-its-capacity.md):
  the load shedding whose shed counter is one of a cell's series.
- [ADR-1526](1526-the-platforms-cluster-secrets-reach-each-cluster-from-aws-parameter-store-through-external-secrets-operator.md):
  the cluster secrets in Parameter Store.
- [ADR-1527](1527-the-hosted-platform-keeps-audit-records-for-90-days-and-a-customer-exports-them-through-the-management-api.md):
  the audit records in the logs.
- [ADR-1530](1530-cells-on-aws-run-on-eks-from-the-published-chart-across-three-zones-with-spot-above-an-on-demand-floor.md):
  the AWS region.
- [ADR-1569](1569-each-cluster-admits-only-signed-images-from-the-platforms-registry.md): the signed mirror.
- [NCodeGroup/landing-zone ADR-1000](https://github.com/NCodeGroup/landing-zone/blob/main/docs/decisions/1000-the-landing-zone-covers-every-vendor.md):
  the landing zone holds NCode Group's vendor accounts.
- Grafana Cloud: [Plans and stack tiers](https://grafana.com/docs/grafana-cloud/platform/pricing-and-usage/stack-plans/)
  and
  [access policies](https://grafana.com/docs/grafana-cloud/security-and-account-management/authentication-and-permissions/access-policies/).
- Grafana: the
  [Kubernetes monitoring chart](https://github.com/grafana/k8s-monitoring-helm/tree/main/charts/k8s-monitoring).
- Issues [#845](https://github.com/NCodeGroup/Identity/issues/845),
  [#908](https://github.com/NCodeGroup/Identity/issues/908), [#1479](https://github.com/NCodeGroup/Identity/issues/1479)
  and [#1480](https://github.com/NCodeGroup/Identity/issues/1480).
