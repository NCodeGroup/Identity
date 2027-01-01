---
description: "NCode.Identity's landing keys — what each key of AGENTS.md's Landing section does and why this project sets it as it does."
applyTo: "AGENTS.md"
---

# Landing keys

What each key of the [Landing](../../AGENTS.md#landing) section of `AGENTS.md` does, and why this project sets it as it
does. The key list itself is in that section, where the template's scripts read it.

## What each key does

`integrate`: `pull-request` pushes the plan's branch and opens a pull request; `direct` pushes to the default branch.
`release`: `none`; `tag` tags the plan's `Release:` version, or the next free one when another plan landed it first;
`tag+release` also publishes a release from that version's section of `changelog`. On GitHub,
`.github/workflows/tag-release.yml` tags and publishes it as the pull request merges, from the `Release:` line
`/ship-plan` writes in its description or the changelog's newest section; `/ship-plan` run after the merge does only
what that workflow didn't. `pre-release`: `tracked`, the default, tracks every change from the first release;
`untracked` keeps the project pre-release until a version tag of 1.0.0 or later, so every text describes the product as
it is, the changelog's `## [Unreleased]` is a catalog that each plan edits in place, and a breaking change needs no
deprecation or migration path, as project-template ADR-0015 says. `draft`: `no`; `yes` opens every pull request as a
draft, as `/ship-plan draft` does. `merge`: `person`, the default, leaves every merge to a person (project-template
ADR-0006); `auto` has `/run-issues`, `/run-issues-all-in` and `/run-feedback` mark a clean pull request ready and turn
on auto-merge once `.template/Test-MergeGate.ps1 -Landing` finds the merge gate complete (project-template ADR-0065);
under either, they recommend no merge while an Actions run on the default branch's newest commit has failed, or a
workflow whose `push` trigger takes that commit has no run on it two hours after it landed (project-template ADR-0067
and ADR-0080). A pull request whose plan names in its Goal, by its URL, each failed run as a run it fixes is the one
exception: they recommend it, and land it under `auto`, without re-running those runs. `follow-ups`: `issues` files a
plan's follow-ups as issues in this repository, `<owner/repo>` in that repository, and `none` files none.
`follow-up-label`: the label those issues get. `gate`: `none`; a command that `/ship-plan`, `/run-issues`,
`/address-feedback` and `/run-feedback` run from the repository root before each push, stopping when it exits non-zero
or changes a file. `protect`: `none`; `hook` makes `.githooks/pre-push` refuse any push to the default branch, for a
host that can't require pull requests. `pr-format`: `none`; `<file>#<heading>` names the section that sets the title and
description of the pull requests `/ship-plan` opens. `review-bots`: the review bots whose findings `/run-issues`,
`/address-feedback` and `/run-feedback` may fix, or `none`; `/run-issues` and `/run-feedback` judge every NCode Review
finding, whatever its severity, and fix each that holds. `max-review-rounds`: after that many rounds of review feedback,
`/run-issues` and `/run-feedback` ask NCode Review for no further review and still fix and answer every finding; a push
that only merges the default branch in counts as no round, and they and `/ship-plan` follow it with `/review`.
`planning`: `none`; `<owner/repo>` names the organization's private planning repository, which holds the epics that span
repositories and the planning that isn't public, while this repository's stories are filed here as sub-issues of those
epics, and `/decompose-issue <owner/repo>#<number>` splits an epic there (project-template ADR-0057). `prelude`: `none`;
one PowerShell command that sets up the shell the workflow's commands run in, which `/ship-plan`, `/run-issues`,
`/address-feedback` and `/run-feedback` dot-source before the gate. `template-feedback`: `NCodeGroup/project-template`,
the default; the repository where every command and prompt the template ships, except `execute-step`, files each problem
its run met with a shipped command, script or file, as an issue labelled `feedback`, or comments on an open one that
covers it; `none` files none, and the lessons a run learns about this project go where `follow-ups` says
(project-template ADR-0092).

## Why this project sets each key as it does

Here the `main` ruleset already requires pull requests through the merge queue
([ADR-1261](../../docs/decisions/1261-the-main-branch-takes-only-reviewed-pull-requests-squash-merged-by-the-merge-queue-past-required-checks.md)),
so `protect` is `none`; every plan that ships is a release tagged on `main`, whose merge publishes the GitHub release
and the release's images, charts and OpenAPI document at its version
([GOVERNANCE.md](../../GOVERNANCE.md#releases-branches--tags)), so `release` is `tag+release`; the family has no stable
release and stores nothing a reader must keep
([ADR-1025](../../docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)),
so `pre-release` is `untracked`; a pull request stays a draft until it is clean
([ADR-1261](../../docs/decisions/1261-the-main-branch-takes-only-reviewed-pull-requests-squash-merged-by-the-merge-queue-past-required-checks.md)),
so `draft` is `yes`; the merge gate (the `main` ruleset, its required checks, NCode Review's approver and the merge
queue, which runs the checks on the merged result one pull request at a time, project-template ADR-0064 and ADR-0904) is
complete, so a clean pull request lands through auto-merge and `merge` is `auto` (project-template ADR-0065); the epics
that span the family's repositories live in the organization's private planning repository, so `planning` is
`NCodeGroup/planning` (project-template ADR-0057); `gate` is the push protocol's local pre-push gate, at the cap of two
that lets it share the machine with other sessions
([ADR-1263](../../docs/decisions/1263-branches-and-pull-requests-run-an-affected-gate-and-the-merge-queue-runs-the-full-gate.md));
NCode Review reviews every pull request (`.github/workflows/code-review.yml`), so `review-bots` is `ncode-review`; the
gate's `brand kit` stage runs Node.js, so `prelude` is `./.template/Use-Node.ps1`, the project template's selector,
which puts the release `.node-version` names on `PATH` through nvs (project-template ADR-0200); a plan's title is
already the conventional commit subject the squash merge takes, so `pr-format` is `none`; and problems with the
template's shipped text are fixed in the template's public repository, so `template-feedback` is
`NCodeGroup/project-template`.

## Pull requests on hold

No run lands a pull request whose description has a `Hold:` line. `/ship-plan` writes one for each check a plan leaves
to a person before the merge, and that person makes the check, marks the pull request ready and merges it
(project-template ADR-0943).
