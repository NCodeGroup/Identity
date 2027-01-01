#!/usr/bin/env pwsh
#requires -version 7

<#
.SYNOPSIS
    Checks the commands build/dod.ps1 runs against a stub dotnet in a fixture repository.

.DESCRIPTION
    The fixture holds the real dod.ps1 and the scripts its test stage reads, a test project, and an empty file for each
    fixture test and script the other stages run, so a run is build-free and only its dotnet commands matter.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$buildFolder = Join-Path $PSScriptRoot '..'
$fixture = Join-Path ([System.IO.Path]::GetTempPath()) "identity-dod-$([guid]::NewGuid().ToString('N'))"
$stub = Join-Path $fixture 'stubs' ($IsWindows ? 'dotnet.cmd' : 'dotnet')
$testCount = 0

function Write-FixtureFile([string]$Path, [string]$Text) {
    $null = [System.IO.Directory]::CreateDirectory((Split-Path -Parent $Path))
    [System.IO.File]::WriteAllText($Path, $Text, [System.Text.UTF8Encoding]::new($false))
}

# Runs the fixture's dod.ps1 in a child process, so its strict mode and throw stay in it, with the stub dotnet first on
# PATH and outside GitHub Actions, whose job summary the child would write to. The stub answers a command with the
# command itself, so a run starts only once dotnet --version shows that dotnet is the stub and that it runs.
function Invoke-DefinitionOfDone([string[]]$Arguments) {
    $saved = @{ PATH = $env:PATH; GITHUB_ACTIONS = $env:GITHUB_ACTIONS }
    try {
        $env:PATH = "$(Split-Path -Parent $stub)$([System.IO.Path]::PathSeparator)$($saved.PATH)"
        $env:GITHUB_ACTIONS = $null
        $answer = try { & dotnet --version 2>&1 } catch { $_ }
        if ("$answer" -cne 'dotnet --version') {
            throw "The fixture's dotnet must be the stub '$stub', but 'dotnet --version' answers: $answer"
        }
        $output = @(& pwsh -NoProfile -File (Join-Path $fixture 'build' 'dod.ps1') @Arguments 2>&1 | ForEach-Object { "$_" })
        return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output }
    }
    finally {
        $env:PATH = $saved.PATH
        $env:GITHUB_ACTIONS = $saved.GITHUB_ACTIONS
    }
}

# Checks that a run passes and that exactly one dotnet command matches each pattern.
function Assert-Commands([string]$Name, [string[]]$Arguments, [string[]]$Patterns) {
    $run = Invoke-DefinitionOfDone $Arguments
    $text = $run.Output -join [Environment]::NewLine
    if ($run.ExitCode -ne 0) {
        throw "Test '$Name' expected a run that passes, got exit code $($run.ExitCode):$([Environment]::NewLine)$text"
    }
    foreach ($pattern in $Patterns) {
        $commands = @($run.Output -cmatch $pattern)
        if ($commands.Count -ne 1) {
            throw "Test '$Name' expected one command matching '$pattern', got $($commands.Count):$([Environment]::NewLine)$text"
        }
    }
    $script:testCount++
    Write-Host "PASS: $Name"
}

try {
    foreach ($script in Get-ChildItem -LiteralPath $buildFolder -Filter '*.ps1' -File) {
        $isReal = $script.Name -cin 'dod.ps1', 'script-helpers.ps1', 'test-projects.ps1'
        $text = if ($isReal) { Get-Content -LiteralPath $script.FullName -Raw } else { '' }
        Write-FixtureFile (Join-Path $fixture 'build' $script.Name) $text
    }
    foreach ($script in Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1' -File) {
        Write-FixtureFile (Join-Path $fixture 'build' 'tests' $script.Name) ''
    }
    foreach ($name in 'A', 'B') {
        Write-FixtureFile (Join-Path $fixture 'tests' "$name.Tests" "$name.Tests.csproj") "<Project Sdk=`"Microsoft.NET.Sdk`" />`n"
    }
    if ($IsWindows) {
        Write-FixtureFile $stub "@echo dotnet %*`r`n@exit /b 0`r`n"
    }
    else {
        Write-FixtureFile $stub "#!/bin/sh`necho `"dotnet `$*`"`nexit 0`n"
        & chmod +x $stub
        if ($LASTEXITCODE -ne 0) {
            throw "chmod could not make the stub dotnet '$stub' executable."
        }
    }

    Assert-Commands 'the fast gate sets no cap by default' @('-Fast') @(
        '^dotnet restore .*NCode\.Identity\.slnx -maxcpucount\z'
        '^dotnet build .* -maxcpucount -p:GeneratePackageOnBuild=false\z'
        '^dotnet test .*tests\.slnf .* -maxcpucount --results-directory .* RunConfiguration\.MaxCpuCount=0\z'
    )
    Assert-Commands 'a cap reaches the restore, the build and the tests of the fast gate' @('-Fast', '-MaxCpuCount', '2') @(
        '^dotnet restore .*NCode\.Identity\.slnx -maxcpucount:2\z'
        '^dotnet build .* -maxcpucount:2 -p:GeneratePackageOnBuild=false\z'
        '^dotnet test .*tests\.slnf .* -maxcpucount:2 --results-directory .* RunConfiguration\.MaxCpuCount=2\z'
    )
    Assert-Commands 'a cap reaches the build and the tests of the full gate' @('-MaxCpuCount', '2') @(
        '^dotnet build .* -maxcpucount:2 -p:PublicRelease=true\z'
        '^dotnet test .*tests\.slnf .* -maxcpucount:2 --results-directory .* RunConfiguration\.MaxCpuCount=2\z'
    )
    Assert-Commands 'a cap reaches each test project of a serial run' @('-Fast', '-Serial', '-MaxCpuCount', '2') @(
        '^dotnet test .*A\.Tests\.csproj .* -maxcpucount:2 '
        '^dotnet test .*B\.Tests\.csproj .* -maxcpucount:2 '
    )

    $run = Invoke-DefinitionOfDone @('-Fast', '-MaxCpuCount', '-1')
    if ($run.ExitCode -eq 0 -or $run.Output -cmatch '^dotnet ') {
        throw "Test 'a negative cap is refused' expected a failure before any command, got exit code $($run.ExitCode):$([Environment]::NewLine)$($run.Output -join [Environment]::NewLine)"
    }
    $testCount++
    Write-Host 'PASS: a negative cap is refused'

    Write-Host "$testCount dod checks passed."
}
finally {
    if (Test-Path -LiteralPath $fixture) {
        Remove-Item -LiteralPath $fixture -Recurse -Force
    }
}
