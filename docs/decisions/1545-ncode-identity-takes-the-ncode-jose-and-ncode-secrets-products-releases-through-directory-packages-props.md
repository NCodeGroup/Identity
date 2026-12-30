# 1545. NCode.Identity takes the NCode.Jose and NCode.Secrets products' releases through Directory.Packages.props

- **Status:** Accepted
- **Date:** 2026-12-06
- **Deciders:** NCode Group
- **Supersedes:** [project-template ADR-0009](project-template/0009-new-dependency-versions-wait-a-cooldown.md), decision 1's cooldown and decision 3's dated exception, for the NCode.Jose and NCode.Secrets packages

## Context

The family versions NCode.Identity's packages, images and charts in lockstep from the root
[`version.json`](../../version.json)
([ADR-1003](1003-the-family-versions-in-lockstep-from-one-version-json-and-ships-source-linked-symbol-packages.md)).
NCodeGroup/Jose versions the NCode.Jose product from its own `version.json`, above every version nuget.org listed for
its packages
([NCodeGroup/Jose ADR-1547](https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1547-ncode-joses-versions-start-at-0-1-0-above-every-version-nuget-org-lists-for-its-packages.md)).
NCodeGroup/Secrets versions the NCode.Secrets product, the key model NCode.Jose builds on, from a `version.json` of its
own, and NCode.Jose takes each NCode.Secrets release as a pinned package
([NCodeGroup/Jose ADR-1592](https://github.com/NCodeGroup/Jose/blob/v0.9.0/docs/decisions/1592-the-key-model-is-the-product-ncode-secrets-in-a-repository-of-its-own-and-a-keys-json-web-key-form-is-ncode-joses.md)
decision 6). The family publishes both products itself, so a plan that needs a new NCode.Jose API takes the release that
ships it on the day it is published, without the cooldown that
[project-template ADR-0009](project-template/0009-new-dependency-versions-wait-a-cooldown.md) gives third-party
dependencies.

## Decision

**NCode.Identity takes each release of the NCode.Jose and NCode.Secrets products from nuget.org by pinning every package
of that product at that release in `Directory.Packages.props`.**

1. **One release per product.** Every package of a product is pinned at one version, the newest stable one nuget.org
   lists when a plan takes it, also a package no project references. NCode.Secrets is pinned at the release the pinned
   NCode.Jose release depends on, or a later one.
2. **Taking a release is a plan.** A plan whose first step is `Take NCodeGroup/Jose <version>` or
   `Take NCodeGroup/Secrets <version>` raises that product's pins, and each pin of a dependency below the version a
   product package names; Dependabot's pull requests raise them as for any package. A release of NCode.Jose that takes
   another NCode.Secrets release is taken with that release in one pull request, so no build sees two versions of the
   key model.
3. **The two products have no cooldown.** Their pins take the newest release the day nuget.org publishes it, and
   Dependabot's `cooldown` excludes every package of both products, so its pull request arrives at once. Every other
   dependency keeps the three-day cooldown.
4. **Three version lines.** `version.json` versions NCode.Identity's packages alone, the NCode.Jose packages' versions
   are NCodeGroup/Jose's, and the NCode.Secrets packages' versions are NCodeGroup/Secrets'.

## Options considered

- **A version range.** Rejected: a restore takes a release no plan reviewed.
- **A pin per package.** Rejected: a product's packages reference each other at one release.
- **One pin per product release (chosen).**
- **Exempting the family's own products from the cooldown (chosen).** The family publishes both products and reviews
  each release before it ships.
- **Waiting three days for every release.** Rejected: a plan that needs a new NCode.Jose API waits on the calendar, not
  on a review.

## Consequences

- Smell: packages of one product at two versions, or an NCode.Secrets pin below the release the NCode.Jose pin names.
- Smell: a cooldown or a dated exception comment on a pin of either product.

## References

- [NCodeGroup/Jose ADR-1547](https://github.com/NCodeGroup/Jose/blob/v0.1.0/docs/decisions/1547-ncode-joses-versions-start-at-0-1-0-above-every-version-nuget-org-lists-for-its-packages.md)
  — the NCode.Jose version line
- [NCodeGroup/Jose ADR-1592](https://github.com/NCodeGroup/Jose/blob/v0.9.0/docs/decisions/1592-the-key-model-is-the-product-ncode-secrets-in-a-repository-of-its-own-and-a-keys-json-web-key-form-is-ncode-joses.md)
  — NCode.Secrets and its release line
- [ADR-1003](1003-the-family-versions-in-lockstep-from-one-version-json-and-ships-source-linked-symbol-packages.md) —
  the lockstep version
- [ADR-1544](1544-ncode-identity-references-the-ncode-jose-product-only-as-packages-from-nuget-org.md) — the product as
  packages
- [`Directory.Packages.props`](../../Directory.Packages.props) — the pins
- [#1012](https://github.com/NCodeGroup/Identity/issues/1012) (this decision)
- [#1047](https://github.com/NCodeGroup/Identity/issues/1047) (builds it)
- [#1106](https://github.com/NCodeGroup/Identity/issues/1106) (pins NCode.Secrets)
- [#1143](https://github.com/NCodeGroup/Identity/issues/1143) (takes NCode.Jose 1.0.0)
- [#1147](https://github.com/NCodeGroup/Identity/issues/1147) (pins every NCode.Jose package)
- [#1160](https://github.com/NCodeGroup/Identity/issues/1160) (takes NCode.Jose 1.2.0)
- [#1145](https://github.com/NCodeGroup/Identity/issues/1145) (takes NCode.Jose 1.6.3 and NCode.Secrets 1.15.0)
- [#1156](https://github.com/NCodeGroup/Identity/issues/1156) (takes NCode.Jose 1.25.0)
- [project-template ADR-0009](project-template/0009-new-dependency-versions-wait-a-cooldown.md) — the cooldown that the two
  products are exempt from
