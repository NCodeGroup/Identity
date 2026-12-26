---
description: "NCode.Identity Helm chart conventions — the templates, values and CI releases of the charts under charts/."
applyTo: "charts/**"
---

# Helm charts

The charts under `charts/` deploy the host and its management console (`ncode-identity-host`) and the global directory
(`ncode-identity-directory`). The `Host chart` and `Directory chart` workflows,
[`host-chart.yml`](../workflows/host-chart.yml) and [`directory-chart.yml`](../workflows/directory-chart.yml), lint and
render every release under each chart's `ci/` and check what it renders and refuses
([ADR-1458](../../docs/decisions/1458-the-host-chart-deploys-the-server-and-an-opt-in-management-console-and-refuses-unsafe-releases.md)).

- ✅ **A template includes a helper that can render nothing only when it renders something.** A helper whose entries all
  sit behind a value, such as an environment helper for an optional setting, still leaves a whitespace-only line where a
  template includes it as `{{- include "…" . | trim | nindent 12 }}`. The YAML parses, but every GitOps diff and
  `kubectl diff` of the release shows the line. Include such a helper inside a `with`, so the line exists only when the
  helper renders something:

  ```yaml
  {{- with include "identity-directory.telemetryEnv" . | trim }}
  {{- . | nindent 12 }}
  {{- end }}
  ```

  A helper that always renders something is included with `| trim` before `nindent`, so a line break that starts its
  text adds no line. The `Render no whitespace-only line` step of each chart's workflow renders every `ci/*-values.yaml`
  and fails on a line that holds only white space. Guard an optional helper even when no CI release leaves it empty,
  since the check sees only the releases under `ci/`.
- ✅ **Every values file under `ci/` is a whole release.** Each `ci/*-values.yaml` lints with `helm lint --strict` and
  renders on its own, without another values file, and each chart's workflow checks every one.
- 👁 **A release the host would refuse fails to render.** A template refuses a combination of values that a host would
  refuse at start, or that would run replicas that share no state, with `fail` and a message that names the values,
  before anything is applied, and the chart's workflow adds a `refuse` line for it. `values.schema.json` refuses an
  unknown or mistyped value.
