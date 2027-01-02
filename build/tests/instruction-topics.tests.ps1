#!/usr/bin/env pwsh
#requires -version 7

<#
.SYNOPSIS
    Checks build/instruction-topics.ps1 against fixture repositories and against the repository's own instruction files.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$checker = Join-Path $PSScriptRoot '..' 'instruction-topics.ps1'
$fixtureRoot = Join-Path ([System.IO.Path]::GetTempPath()) "identity-instruction-topics-$([guid]::NewGuid().ToString('N'))"
$testCount = 0
$linkedNames = 'audit', 'charts', 'csharp-production', 'csharp-testing', 'repository'

function Get-Instruction([string]$Globs, [string]$Body = '') {
    return "---`ndescription: `"d`"`napplyTo: `"$Globs`"`n---`n`n# Title`n$Body"
}

function Get-Rule([string]$Name, [string[]]$Globs) {
    $paths = ($Globs | ForEach-Object { "  - `"$_`"`n" }) -join ''
    return "---`npaths:`n$paths---`n`nRead ``.github/instructions/$Name.instructions.md``.`n"
}

function Get-Index([string[]]$Names) {
    $lines = ($Names | ForEach-Object { "- [``$_.instructions.md``]($_.instructions.md), when it applies.`n" }) -join ''
    return "`n## Topic files`n`n$lines`n## 1. Rules`n"
}

function Get-Guide([string[]]$Names) {
    $lines = ($Names | ForEach-Object { "[``$_.instructions.md``](.github/instructions/$_.instructions.md)`n" }) -join ''
    return "# Guide`n`n$lines"
}

# The files of a repository with one topic of each core file, a file for one kind of work, one for every task and one
# only a link leads to, and no problem, by path.
function Get-GoodFile {
    return [ordered]@{
        'AGENTS.md'                                                = Get-Guide $linkedNames
        '.template/template-owned.txt'                             = ".github/instructions/csharp.instructions.md`n.claude/rules/csharp.md`n"
        '.github/instructions/audit.instructions.md'               = Get-Instruction '.github/instructions/audit.instructions.md'
        '.github/instructions/charts.instructions.md'              = Get-Instruction 'charts/**'
        '.github/instructions/repository.instructions.md'          = Get-Instruction '**'
        '.github/instructions/csharp-production.instructions.md'   = Get-Instruction 'src/**/*.cs' (Get-Index 'csharp-store')
        '.github/instructions/csharp-testing.instructions.md'      = Get-Instruction 'tests/**/*.cs' (Get-Index 'csharp-testing-host')
        '.github/instructions/csharp-store.instructions.md'        = Get-Instruction 'src/**/*Store.cs,src/Data?/*.cs'
        '.github/instructions/csharp-testing-host.instructions.md' = Get-Instruction 'tests/*Host*/**/*.cs'
        '.github/instructions/csharp.instructions.md'              = '# No scope: the template owns it'
        '.claude/rules/charts.md'                                  = Get-Rule 'charts' 'charts/**'
        '.claude/rules/csharp.md'                                  = '# The template owns it'
        '.claude/rules/repository.md'                              = '@../../.github/instructions/repository.instructions.md'
        '.claude/rules/csharp-production.md'                       = Get-Rule 'csharp-production' 'src/**/*.cs'
        '.claude/rules/csharp-testing.md'                          = Get-Rule 'csharp-testing' 'tests/**/*.cs'
        '.claude/rules/csharp-store.md'                            = Get-Rule 'csharp-store' 'src/**/*Store.cs', 'src/Data?/*.cs'
        '.claude/rules/csharp-testing-host.md'                     = Get-Rule 'csharp-testing-host' 'tests/*Host*/**/*.cs'
        'charts/app/Chart.yaml'                                    = ''
        'src/UserStore.cs'                                         = ''
        'src/Data1/Row.cs'                                         = ''
        'tests/My.Host.Tests/A/HostTests.cs'                       = ''
        'tests/My.Pages.Tests/BundleFactAttribute.cs'              = ''
        'tests/My.Pages.Tests/PageTests.cs'                        = ''
    }
}

# Writes the good files, with the given ones replaced, or left out when their value is $null, and checks the problems.
function Assert-Problems([string]$Name, [hashtable]$Changes, [string[]]$Expected) {
    $root = Join-Path $fixtureRoot ([guid]::NewGuid().ToString('N'))
    $files = Get-GoodFile
    foreach ($path in $Changes.Keys) { $files[$path] = $Changes[$path] }
    foreach ($path in $files.Keys) {
        if ($null -eq $files[$path]) { continue }
        $full = Join-Path $root $path
        $null = [System.IO.Directory]::CreateDirectory((Split-Path -Parent $full))
        Set-Content -LiteralPath $full -Value $files[$path] -NoNewline
    }
    git init --quiet $root
    if ($LASTEXITCODE -ne 0) { throw "git init failed in $root." }

    $problems = @(& $checker -Root $root)
    if (($problems -join "`n") -cne ($Expected -join "`n")) {
        throw "Test '$Name' expected:`n$($Expected -join "`n")`ngot:`n$($problems -join "`n")"
    }
    $script:testCount++
    Write-Host "PASS: $Name"
}

$charts = '.github/instructions/charts.instructions.md'
$chartsRule = '.claude/rules/charts.md'
$store = '.github/instructions/csharp-store.instructions.md'
$storeRule = '.claude/rules/csharp-store.md'
$hostTopic = '.github/instructions/csharp-testing-host.instructions.md'

try {
    Assert-Problems 'files that agree have no problem' @{} @()

    Assert-Problems 'an instruction file AGENTS.md does not link is reported, whatever else names it' @{
        'AGENTS.md' = (Get-Guide ($linkedNames -cne 'charts')) + "Read ``$charts``.`n"
    } @("${charts}: AGENTS.md doesn't link it")

    Assert-Problems 'a core file AGENTS.md does not link is reported' @{
        'AGENTS.md' = Get-Guide ($linkedNames -cne 'csharp-testing')
    } @(".github/instructions/csharp-testing.instructions.md: AGENTS.md doesn't link it")

    Assert-Problems 'an instruction file for one kind of work without a rules file is reported' @{ $chartsRule = $null } @(
        "${charts}: there is no $chartsRule, so Claude Code never loads it"
    )

    Assert-Problems 'a rules file with paths for a file of every task is reported' @{
        '.claude/rules/repository.md' = Get-Rule 'repository' 'src/**/*.cs'
    } @('.claude/rules/repository.md: its paths name src/**/*.cs, which the applyTo of .github/instructions/repository.instructions.md lacks')

    Assert-Problems 'a topic file without a rules file is reported' @{ $storeRule = $null } @(
        "${store}: there is no $storeRule, so Claude Code never loads it"
    )

    Assert-Problems 'a rules file without an instruction file is reported' @{
        '.claude/rules/csharp-gone.md' = Get-Rule 'csharp-gone' 'src/**/*.cs'
    } @('.claude/rules/csharp-gone.md: there is no .github/instructions/csharp-gone.instructions.md')

    Assert-Problems 'each glob only one of the two files names is reported' @{
        $storeRule = Get-Rule 'csharp-store' 'src/**/*Store.cs', 'src/**/*Row.cs'
    } @(
        "${storeRule}: its paths lack src/Data?/*.cs, which the applyTo of $store names"
        "${storeRule}: its paths name src/**/*Row.cs, which the applyTo of $store lacks"
    )

    Assert-Problems 'a rules file that names another instruction file is reported' @{
        $storeRule = Get-Rule 'csharp-other' 'src/**/*Store.cs', 'src/Data?/*.cs'
    } @("${storeRule}: it doesn't name $store")

    Assert-Problems 'a topic file its core file does not list is reported, wherever else that file links it' @{
        '.github/instructions/csharp-production.instructions.md' =
        Get-Instruction 'src/**/*.cs' ((Get-Index @()) + '- [`x`](csharp-store.instructions.md)')
    } @("${store}: the Topic files list of csharp-production.instructions.md doesn't name it")

    Assert-Problems 'a testing topic belongs to the testing core file' @{
        '.github/instructions/csharp-testing.instructions.md'    = Get-Instruction 'tests/**/*.cs' (Get-Index @())
        '.github/instructions/csharp-production.instructions.md' =
        Get-Instruction 'src/**/*.cs' (Get-Index 'csharp-store', 'csharp-testing-host')
    } @('.github/instructions/csharp-testing-host.instructions.md: the Topic files list of csharp-testing.instructions.md doesn''t name it')

    Assert-Problems 'a glob that matches no file is reported, and * and ? stay inside a folder' @{
        $store     = Get-Instruction 'src/**/*Store.cs,src/*Row.cs,src?Data1/*.cs'
        $storeRule = Get-Rule 'csharp-store' 'src/**/*Store.cs', 'src/*Row.cs', 'src?Data1/*.cs'
    } @(
        "${store}: its glob src/*Row.cs matches no file"
        "${store}: its glob src?Data1/*.cs matches no file"
    )

    Assert-Problems 'each test type a testing topic names outside its applyTo is reported' @{
        $hostTopic = Get-Instruction 'tests/*Host*/**/*.cs' 'Read `[BundleFact]` and `PageTests.Get_Always_Works`.'
    } @(
        "${hostTopic}: it names the type in tests/My.Pages.Tests/BundleFactAttribute.cs, which its applyTo doesn't cover"
        "${hostTopic}: it names the type in tests/My.Pages.Tests/PageTests.cs, which its applyTo doesn't cover"
    )

    Assert-Problems 'a test type is read from anywhere in a code span, also one that wraps' @{
        $hostTopic = Get-Instruction 'tests/*Host*/**/*.cs' "Read ``new PageTests()`` and ``Assert.Equal(`nBundleFactAttribute)``."
    } @(
        "${hostTopic}: it names the type in tests/My.Pages.Tests/BundleFactAttribute.cs, which its applyTo doesn't cover"
        "${hostTopic}: it names the type in tests/My.Pages.Tests/PageTests.cs, which its applyTo doesn't cover"
    )

    Assert-Problems 'a test type a topic names is covered by one file of its name, and a name outside tests/ is skipped' @{
        $hostTopic                          = Get-Instruction 'tests/*Host*/**/*.cs' 'Read `HostTests` and `UserStore`.'
        'tests/My.Pages.Tests/HostTests.cs' = ''
    } @()

    Assert-Problems 'a production topic may name a type outside its applyTo' @{
        $store = Get-Instruction 'src/**/*Store.cs,src/Data?/*.cs' 'Read `PageTests` and `HostTests`.'
    } @()

    Assert-Problems 'an instruction file without an applyTo is reported' @{ $store = '# No scope' } @(
        "${store}: it has no applyTo, so it loads in every session"
    )

    Assert-Problems 'a missing core file is reported' @{
        '.github/instructions/csharp-testing.instructions.md' = $null
        '.claude/rules/csharp-testing.md'                     = $null
    } @(
        '.github/instructions/csharp-testing.instructions.md: the core file is missing'
        '.github/instructions/csharp-testing-host.instructions.md: the Topic files list of csharp-testing.instructions.md doesn''t name it'
    )

    $problems = @(& $checker)
    if ($problems.Count -gt 0) { throw "The repository's own instruction files have problems:`n$($problems -join "`n")" }
    $testCount++
    Write-Host "PASS: the repository's own instruction files have no problem"
}
finally {
    if (Test-Path -LiteralPath $fixtureRoot) { Remove-Item -LiteralPath $fixtureRoot -Recurse -Force }
}

Write-Host "$testCount instruction-topics checks passed."
