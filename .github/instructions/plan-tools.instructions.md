---
description: "NCode.Identity's plan-and-execute workflow in each tool — VS Code, Copilot CLI and Claude Code — and its Local and Copilot customizations."
applyTo: ".github/agents/**,.github/prompts/**,.github/skills/**,build/agent-customizations.ps1,build/tests/agent-customizations.tests.ps1"
---

# The plan-and-execute workflow in each tool

How each tool runs the [plan-and-execute workflow](../../AGENTS.md#plan-and-execute-workflow) of `AGENTS.md`.

## Tools

- **VS Code** (session target Local): pick the **Copilot Planner** agent **and Claude Opus 5.5 in the model picker** —
  in a Local session, choosing an agent from the picker keeps the selected model (an agent file's `model` applies to it
  only as a subagent, and each handoff button selects its own). Review `PLAN.md`, then either **Run all steps with
  subagents** (the Copilot Orchestrator on Claude Sonnet 5.5 delegates each step to a Copilot Implementer subagent on
  Claude Sonnet 5.5, runs the step's check, and hands each escalation to a Copilot Planner subagent on Opus to re-plan;
  its agent file grants the subagent tool, so nothing needs enabling) or step through with **Execute next step** and
  **Re-plan with the planner**. Finish with **Review the work** (Sonnet) and execute the fix steps it queues. The
  planning prompts — `/plan-feature`, `/plan-bugfix`, `/plan-refactor`, `/plan-tests`, `/plan-migration`,
  `/plan-performance`, `/plan-security`, `/plan-docs`, and `/handoff-plan` after planning in conversation — select Opus
  themselves but run in the built-in Agent, which has no handoff buttons: continue by picking **Copilot Orchestrator**
  with Claude Sonnet 5.5 and asking it to execute `PLAN.md`.
- **Copilot CLI:** start on Opus — `copilot --model claude-opus-5.5 --reasoning-effort high` — and run
  `/plan-feature …`; then select Sonnet with `/model claude-sonnet-5.5` and run `/orchestrate-plan`, which delegates
  each step to the `plan-executor` agent on `claude-sonnet-5.5` and each re-plan to the `planning-stage` agent on
  `claude-opus-5.5`, then `/review-plan-diff`.
- **VS Code (session target Copilot):** use the same skills as Copilot CLI. Select **Claude Opus 5.5** in the model
  picker before `/plan-feature …`, and **Claude Sonnet 5.5** before `/orchestrate-plan` or `/review-plan-diff`; a skill
  runs on the session's model and cannot switch it. The orchestrator delegates execution and re-planning as above.
  Select the intended execution model before running `/execute-step` yourself. Selecting Auto for the planning session
  does not become Opus merely because the corresponding Local prompt selects it. If this session cannot delegate to the
  Claude Sonnet 5.5 executor, select Claude Sonnet 5.5 yourself, run `/execute-step` one step at a time, and switch to
  Claude Opus 5.5 only to re-plan a step. Do not hand-edit generated agents to work around a session-specific
  model-availability error.
- **Claude Code** (CLI, VS Code extension or desktop app): run `/plan-feature …` and the other planning commands on
  Claude Opus 5.5, and `/orchestrate-plan` (from another session, `/orchestrate-plan <name>`) on Claude Sonnet 5.5: it
  delegates each step to the `plan-executor` subagent on Claude Sonnet 5.5 and each re-plan to a subagent on Opus, and
  `/review-plan-diff` reviews the result. [`.claude/rules/agents.md`](../../.claude/rules/agents.md) imports
  `AGENTS.md`. The subagent runs every command, its Done-when check included, with the PowerShell tool, which Claude
  Code allows in a worktree, so a plan whose steps run commands rather than edit files runs in its worktree like any
  other.

## Local and Copilot customizations

**Both session targets are intentionally supported.** Each workflow has a Local adapter under
[`.github/prompts/`](../../.github/prompts/) and a Copilot adapter under [`.github/skills/`](../../.github/skills/).
Local supports prompt-specific agent/model/tool selection; Copilot uses skills and the session's selected model. Both
copies appearing in Local's slash menu is expected, not unfinished migration work. Claude Code reads its own copies of
the same workflows from `.claude/commands/` and `.claude/command-parts/`, which the template generates from the same
sources, so the customization check does not compare them.

The [customization check](../../build/agent-customizations.ps1) enforces matching command names, descriptions and
ordered workflow bodies, allowing only the argument syntax and relative-link depth differences between formats. A skill
the template splits into parts
([project-template ADR-0906](../../docs/decisions/project-template/0906-a-shipped-skill-longer-than-one-read-is-split-into-parts-in-its-own-folder.md))
is compared with each part back where the line that names it stands and its note and list of parts dropped. It also
rejects prompt-only settings and invocation-control flags in skills. Its
[fixture tests](../../build/tests/agent-customizations.tests.ps1) run as the first Definition-of-Done stage, including
checks against the real repository. Run them directly with
`pwsh -NoProfile -File .\build\tests\agent-customizations.tests.ps1`. After `./.template/Update-Project.ps1` brings in a
new template version, run this check. Skills may be selected automatically by the model; their descriptions and workflow
instructions guide their use. Manual-only selection is not a requirement of this design.

**Do not bulk-migrate these repository prompts.** Copilot's **Review Migrations** banner detects prompt files it cannot
read, but this repository already provides their skill equivalents. Use **Ignore** for the workspace **Convert Prompt to
Skills** group; **Show Ignored Migrations** restores it. This changes only the migration UI, not which files the runtime
can read. Generic conversion loses prompt-specific agent/model/tool selection and adds `disable-model-invocation: true`,
which is not part of our supported skill configuration. User-profile customizations are separate: review any such
entries individually rather than assuming the repository skills cover them. See
[ADR-1170](../../docs/decisions/1170-agent-work-is-planned-on-claude-opus-and-executed-step-by-step-on-claude-sonnet.md#dual-runtime-customization-contract).
