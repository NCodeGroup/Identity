#!/usr/bin/env pwsh
#requires -version 7

<#
.SYNOPSIS
    Checks that each instruction file loads for the work it governs, in every agent.

.DESCRIPTION
    AGENTS.md holds what every task needs and links each file of .github/instructions/ with the work that needs it.
    Copilot loads such a file by its applyTo, and Claude Code by the .claude/rules/ file of the same name and its paths
    (ADR-1170). An applyTo of ** alone loads the file in every session, so its rules file has no paths, and an applyTo
    that names only the file itself leaves it to a reader AGENTS.md sends there, so it needs no rules file.

    The C# conventions are in two core files, csharp-production and csharp-testing, and in topic files,
    csharp-<topic>.instructions.md, whose applyTo names the code each governs. An agent reads a topic file for a change
    no path shows by the line that names it under the core file's Topic files heading, in the place of a link in
    AGENTS.md. A topic file whose name starts with csharp-testing- belongs to csharp-testing, and every other one to
    csharp-production.

    The applyTo of a testing topic covers each test type the topic names in a code span, such as a test helper or an
    example test: a type whose file, named for it, is under tests/, where an attribute's file can end in Attribute. A
    project that holds such a type holds tests the topic's rules govern.

    The files .template/template-owned.txt lists are the project template's, whose own tests check them, so the check
    skips them.

    Outputs one string per problem, and nothing when clean:
    - a core file that is missing;
    - an instruction file with no applyTo;
    - an instruction file that AGENTS.md doesn't link, or, for a topic file, that its core file's Topic files list
      doesn't name;
    - a test type that a testing topic names and its applyTo doesn't cover;
    - an instruction file with no .claude/rules/ file of its name, or one whose paths are other globs or that doesn't
      name the instruction file;
    - a .claude/rules/csharp-*.md file with no instruction file of its name;
    - a glob that matches no file Git tracks or would add.

.PARAMETER Root
    The repository root. Defaults to the repository this script is in.

.EXAMPLE
    ./build/instruction-topics.ps1
#>
[CmdletBinding()]
param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot)
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$instructions = Join-Path $Root '.github' 'instructions'
$rules = Join-Path $Root '.claude' 'rules'

# The files of the project template, which a template update replaces and the template's own tests check.
$templateOwned = @(Get-Content -LiteralPath (Join-Path $Root '.template' 'template-owned.txt'))
$guide = Get-Content -Raw -LiteralPath (Join-Path $Root 'AGENTS.md')
$coreNames = 'csharp-production', 'csharp-testing'

# The pattern of a glob for a line of the file list: ** is any number of folders, and * and ? stay inside one.
function Get-GlobPattern([string]$Glob) {
    $source = [regex]::Replace($Glob, '\*\*/|\*\*|[*?]|[^*?]+', {
            param($match)
            switch -CaseSensitive ($match.Value) {
                '**/' { '(?:[^\n]*/)?' }
                '**' { '[^\n]*' }
                '*' { '[^/\n]*' }
                '?' { '[^/\n]' }
                default { [regex]::Escape($match.Value) }
            }
        })
    return "(?m)^$source`$"
}

$trackedFiles = @(git -C $Root ls-files --cached --others --exclude-standard)
if ($LASTEXITCODE -ne 0) { throw "git ls-files failed in $Root with exit code $LASTEXITCODE." }
$fileList = $trackedFiles -join "`n"

# The C# files under tests/, by their names without the extension, which are the names of the types they hold.
$testFiles = [System.Collections.Hashtable]::new([StringComparer]::Ordinal)
foreach ($path in $trackedFiles) {
    if ($path -cnotmatch '^tests/(?:.*/)?(?<type>[^/]+)\.cs\z') { continue }
    $type = $Matches['type']
    $testFiles[$type] = @($testFiles[$type] | Where-Object { $_ }) + $path
}

# The files under tests/ that hold a type a text names anywhere in a code span, such as `[Name]` or `new Name()`,
# where no file of that type matches a pattern. A code span may wrap within its paragraph.
function Get-UncoveredTestFile([string]$Text, [string[]]$Patterns) {
    $spans = [regex]::Matches($Text, '`(?<code>(?:[^`\n]|\n(?![ \t]*\n))+)`')
    $names = @(foreach ($span in $spans) {
            [regex]::Matches($span.Groups['code'].Value, '[A-Za-z_][A-Za-z0-9_]*') | ForEach-Object Value
        })
    foreach ($name in $names | Sort-Object -Unique -CaseSensitive) {
        $files = @(foreach ($type in $name, "${name}Attribute") { $testFiles[$type] | Where-Object { $_ } })
        $covered = @(foreach ($pattern in $Patterns) { $files -cmatch $pattern })
        if ($covered.Count -eq 0) { $files }
    }
}

# The names each core file's Topic files list links, by core file.
$indexed = @{}
foreach ($core in $coreNames) {
    $path = Join-Path $instructions "$core.instructions.md"
    if (-not (Test-Path -LiteralPath $path)) {
        ".github/instructions/$core.instructions.md: the core file is missing"
        $indexed[$core] = @()
        continue
    }
    $text = (Get-Content -Raw -LiteralPath $path) -replace "`r`n", "`n"
    $section = [regex]::Match($text, '(?ms)^## Topic files\n(?<body>.*?)(?=^## |\z)').Groups['body'].Value
    $links = [regex]::Matches($section, '(?m)^- \[`[^`\n]+`\]\((?<name>csharp-[a-z-]+)\.instructions\.md\)')
    $indexed[$core] = @($links | ForEach-Object { $_.Groups['name'].Value })
}

$names = @(Get-ChildItem -LiteralPath $instructions -File -Filter '*.instructions.md' |
        Where-Object { ".github/instructions/$($_.Name)" -cnotin $templateOwned } |
        ForEach-Object { $_.Name -creplace '\.instructions\.md\z', '' } |
        Sort-Object)

foreach ($name in $names) {
    $file = ".github/instructions/$name.instructions.md"
    $text = (Get-Content -Raw -LiteralPath (Join-Path $instructions "$name.instructions.md")) -replace "`r`n", "`n"
    $scope = [regex]::Match($text, '\A---\n(?:[^\n]*\n)*?applyTo: "(?<globs>[^"\n]+)"\n(?:[^\n]*\n)*?---\n')
    if (-not $scope.Success) {
        "${file}: it has no applyTo, so it loads in every session"
        continue
    }
    $globs = @($scope.Groups['globs'].Value -split ',' | ForEach-Object { $_.Trim() })

    foreach ($glob in $globs) {
        $pattern = Get-GlobPattern $glob
        if (-not [regex]::IsMatch($fileList, $pattern)) { "${file}: its glob $glob matches no file" }
    }

    if (-not $name.StartsWith('csharp-', [StringComparison]::Ordinal) -or $name -cin $coreNames) {
        if (-not $guide.Contains("]($file)", [StringComparison]::Ordinal)) { "${file}: AGENTS.md doesn't link it" }
    }
    else {
        $core = if ($name.StartsWith('csharp-testing-', [StringComparison]::Ordinal)) { 'csharp-testing' } else { 'csharp-production' }
        if ($name -cnotin $indexed[$core]) { "${file}: the Topic files list of $core.instructions.md doesn't name it" }
        if ($core -ceq 'csharp-testing') {
            $patterns = @($globs | ForEach-Object { Get-GlobPattern $_ })
            foreach ($path in Get-UncoveredTestFile $text $patterns) {
                "${file}: it names the type in $path, which its applyTo doesn't cover"
            }
        }
    }

    if ($globs.Count -eq 1 -and $globs[0] -ceq $file) { continue }

    $rulePath = Join-Path $rules "$name.md"
    if (-not (Test-Path -LiteralPath $rulePath)) {
        "${file}: there is no .claude/rules/$name.md, so Claude Code never loads it"
        continue
    }
    $rule = (Get-Content -Raw -LiteralPath $rulePath) -replace "`r`n", "`n"
    $front = [regex]::Match($rule, '\A---\n(?<body>.*?)\n---\n', 'Singleline').Groups['body'].Value
    $paths = @([regex]::Matches($front, '(?m)^\s*- "(?<glob>[^"\n]+)"$') | ForEach-Object { $_.Groups['glob'].Value })
    # A rules file without paths loads in every session, which is what an applyTo of ** alone means.
    $scoped = @(if ($globs.Count -ne 1 -or $globs[0] -cne '**') { $globs })
    foreach ($glob in $scoped) {
        if ($glob -cnotin $paths) { ".claude/rules/$name.md: its paths lack $glob, which the applyTo of $file names" }
    }
    foreach ($glob in $paths) {
        if ($glob -cnotin $scoped) { ".claude/rules/$name.md: its paths name $glob, which the applyTo of $file lacks" }
    }
    if (-not $rule.Contains($file, [StringComparison]::Ordinal)) { ".claude/rules/$name.md: it doesn't name $file" }
}

$ruleNames = @(Get-ChildItem -LiteralPath $rules -File -Filter 'csharp*.md' -ErrorAction Ignore |
        Where-Object { ".claude/rules/$($_.Name)" -cnotin $templateOwned } |
        ForEach-Object { $_.BaseName } |
        Sort-Object)
foreach ($name in $ruleNames) {
    if ($name -cnotin $names) { ".claude/rules/$name.md: there is no .github/instructions/$name.instructions.md" }
}
