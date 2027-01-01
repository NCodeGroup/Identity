---
description: "NCode.Identity PowerShell conventions — the build scripts under build/ and their fixture tests."
applyTo: "**/*.ps1"
---

# PowerShell scripts

The build scripts under `build/` are PowerShell 7 and run under `Set-StrictMode -Version Latest` with
`$ErrorActionPreference = 'Stop'`.

- **An `if`, `switch` or loop used as a value unrolls its output.** An empty array it yields becomes `$null`, and a
  single item becomes that item, so `$x.Count` throws under strict mode. Wrap the whole statement in `@(...)` when the
  value must be an array: `$projects = @(if ($all) { $every } else { $selected })`. Wrapping each branch is not enough.
- **An argument to a native command expands only a bare variable.** `gh api -f body=$replies[$id]` passes the
  dictionary's type name followed by `[$id]`, because `[...]` and `.Member` stay literal text. Pass an indexed or member
  value as a subexpression: `-f "body=$($replies[$id])"`.
- **A script that unsets or restores an environment variable passes `[NullString]::Value`, never `$null`.** PowerShell
  converts the `$null` argument of `[System.Environment]::SetEnvironmentVariable($name, $null)` to an empty string, so
  the variable is set to `''` instead of removed, and `Test-Path env:<name>` stays `True`. A fixture test that runs in
  `build/dod.ps1`'s own process and restores a variable that was unset with `$null` leaves it blank for every later
  stage, and its own cases still pass, because a blank value is as falsy as an absent one (`Set-EnvironmentValue` in
  `build/tests/Use-PinnedNode.tests.ps1`).
- **A pattern that validates a whole value anchors with `\z`, names digits as `[0-9]` and states its case.** In .NET `$`
  also matches before a trailing line break, `\d` matches any Unicode digit and `-match` ignores case, so
  `-match '^\d+$'` accepts a value that ends in a line break or is written in Arabic-Indic digits. Write
  `-cmatch '^[0-9]+\z'`, and `-imatch` where the format itself ignores case, such as a Dockerfile instruction
  (`build/node-image-pins.ps1`).
- **A script given several values for one parameter gets them in its own process.** `pwsh -File` passes each argument as
  a literal string, so `pwsh -File build/doc-comment-fill.ps1 -Path a, b` binds `a,` to `-Path` and `b` to the next
  positional parameter, `-Root`. A plan's Done-when, or any caller that passes several paths, runs the script in its own
  process with an array: `& ./build/doc-comment-fill.ps1 -Path 'a', 'b'`.
- **`build/doc-comment-fill.ps1` exits 1 when it lists a paragraph to refill, and 0 when it lists none.** A plan's
  Done-when, or any script that judges its result, reads its exit code,
  `& ./build/doc-comment-fill.ps1 -Path 'a.md'; exit $LASTEXITCODE`, or counts the lines it prints,
  `@(& ./build/doc-comment-fill.ps1 -Path 'a.md').Count -eq 0`, as `build/dod.ps1`'s doc comment fill stage counts them.
  A run that fails, such as one given a `-Base` with no merge base or a `-Path` that names no file, throws, and a
  `pwsh -File` run of it exits 1 too.
- **A script checks its prerequisites after it knows it has work.** A run that selects nothing, such as
  `./build/e2e.ps1 -Affected` with no suite affected, reports its verdict without requiring Docker or a build.
- **A prerequisite check tells a missing tool from a broken one.** `Get-Command` alone decides that a tool is not on
  `PATH`; a check that runs the tool captures its output (`@(pnpm --version 2>&1)`) and puts its first non-empty line in
  the thrown message, so a broken install is reported with its own error, never as a missing one (`build/e2e.ps1`'s pnpm
  check).
- **A script's fixture test** lives under `build/tests/` as `<script>.tests.ps1`, and `build/dod.ps1` runs it as an
  early, build-free stage. A fixture is a temporary directory, and a git repository when the script reads git, that the
  test deletes in a `finally` block. Run a script whose `return` or `throw` the test asserts in a child
  `pwsh -NoProfile -File` process.
- **A fixture test proves a stub command by running it, never by looking it up.** PowerShell finds a file on `PATH` that
  isn't executable, `Get-Command` included, and only the call fails, with `Program '<name>' failed to run`. A test that
  expects a failure then passes for the wrong reason, and any other fails with a message that doesn't name the cause. So
  the test checks `chmod`'s exit code, runs the stub once and stops with a message that names it (`New-Stubs` in
  `build/tests/e2e.tests.ps1`). A `.ps1` stub needs neither check nor `chmod`, because PowerShell runs it itself.
- **A function two build scripts need lives once, in `build/script-helpers.ps1`.** A script dot-sources it after
  `$ErrorActionPreference`, with `. (Join-Path $PSScriptRoot 'script-helpers.ps1')`, and
  `build/tests/script-helpers.tests.ps1` tests each function; a script never carries its own copy. A workflow whose
  `paths` filter names a script that dot-sources it names `build/script-helpers.ps1` too
  (`.github/workflows/frontend.yml`).
- **A child's error message wraps at its console's width.** PowerShell's error view breaks a thrown message at spaces to
  fit the console and starts each continuation line with a `|` gutter, so a fixture test compares a child run's output
  with the gutters removed and each whitespace run collapsed to one space (`Get-ComparableText` in
  `build/tests/e2e.tests.ps1`), never with `Contains` on the raw output.
- 👁 **`dod.ps1` prints its stage markers and the final `Definition of Done: PASSED` verdict via `Write-Host`,** which
  bypasses the PowerShell pipeline. `./build/dod.ps1 2>&1 | Out-File run.log` therefore captures the nested tool output
  but **silently drops the verdict line**, making a passing run look inconclusive. To capture everything, tee the
  console stream (`./build/dod.ps1 *>&1 | Tee-Object run.log`) or just read the verdict off the console.
- 👁 **A `build/*.ps1` script keeps a blank line between its `#requires` line and its `<#` help block.** PowerShell
  reads line comments that touch the block as part of it, so the shebang and `#requires` lines hide the help and
  `Get-Help ./build/<script>.ps1` shows only the generated syntax. The DoD's `build script help` stage
  ([`build/tests/script-help.tests.ps1`](../../build/tests/script-help.tests.ps1)) fails a script whose help does not
  parse.
