#!/usr/bin/env pwsh
#requires -version 7

<#
.SYNOPSIS
    Checks that each C# topic instruction file loads for the code it governs, in every agent.

.DESCRIPTION
    The C# conventions are in two core files, csharp-production and csharp-testing, and in topic files,
    csharp-<topic>.instructions.md, whose applyTo names the code each governs (ADR-1170). Copilot loads a topic file by
    its applyTo, Claude Code by the paths of the .claude/rules/ file of the same name, and either reads it for a change no
    path shows by the line that names it under the core file's Topic files heading. A topic file whose name starts with
    csharp-testing- belongs to csharp-testing, and every other one to csharp-production.

    Outputs one string per problem, and nothing when clean:
    - a core file that is missing;
    - an instruction file with no applyTo;
    - an instruction file with no .claude/rules/ file of its name, or one whose paths are other globs or that doesn't name
      the instruction file;
    - a .claude/rules/csharp-*.md file with no instruction file of its name;
    - a topic file its core file's Topic files list doesn't name;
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
$templateNames = 'csharp', 'csharp-tests'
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

$names = @(Get-ChildItem -LiteralPath $instructions -File -Filter 'csharp*.instructions.md' |
        ForEach-Object { $_.Name -creplace '\.instructions\.md\z', '' } |
        Where-Object { $_ -cnotin $templateNames } |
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

    if ($name -cnotin $coreNames) {
        $core = if ($name.StartsWith('csharp-testing-', [StringComparison]::Ordinal)) { 'csharp-testing' } else { 'csharp-production' }
        if ($name -cnotin $indexed[$core]) { "${file}: the Topic files list of $core.instructions.md doesn't name it" }
    }

    $rulePath = Join-Path $rules "$name.md"
    if (-not (Test-Path -LiteralPath $rulePath)) {
        "${file}: there is no .claude/rules/$name.md, so Claude Code never loads it"
        continue
    }
    $rule = (Get-Content -Raw -LiteralPath $rulePath) -replace "`r`n", "`n"
    $front = [regex]::Match($rule, '\A---\n(?<body>.*?)\n---\n', 'Singleline').Groups['body'].Value
    $paths = @([regex]::Matches($front, '(?m)^\s*- "(?<glob>[^"\n]+)"$') | ForEach-Object { $_.Groups['glob'].Value })
    foreach ($glob in $globs) {
        if ($glob -cnotin $paths) { ".claude/rules/$name.md: its paths lack $glob, which the applyTo of $file names" }
    }
    foreach ($glob in $paths) {
        if ($glob -cnotin $globs) { ".claude/rules/$name.md: its paths name $glob, which the applyTo of $file lacks" }
    }
    if (-not $rule.Contains($file, [StringComparison]::Ordinal)) { ".claude/rules/$name.md: it doesn't name $file" }
}

$ruleNames = @(Get-ChildItem -LiteralPath $rules -File -Filter 'csharp*.md' -ErrorAction Ignore |
        ForEach-Object { $_.BaseName } |
        Where-Object { $_ -cnotin $templateNames } |
        Sort-Object)
foreach ($name in $ruleNames) {
    if ($name -cnotin $names) { ".claude/rules/$name.md: there is no .github/instructions/$name.instructions.md" }
}
