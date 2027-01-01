#!/usr/bin/env pwsh
#requires -version 7

<#
.SYNOPSIS
    Checks the pnpm that build/frontend-install.ps1 selects, against a fixture repository and stub pnpm, npm and dotnet
    commands, with no network access.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script = Join-Path $PSScriptRoot '..' 'frontend-install.ps1'
$fixtureName = "identity-frontend-install-$([guid]::NewGuid().ToString('N'))"
$fixtureRoot = Join-Path ([System.IO.Path]::GetTempPath()) $fixtureName
$pwshPath = [System.Environment]::ProcessPath
$pinnedPnpm = '10.0.0'
$frozenInstall = 'pnpm install --frozen-lockfile --config.confirm-modules-purge=false'
$testCount = 0

# Writes a stub command, a <name>.ps1 that holds the given lines, into a folder.
function New-StubCommand([string]$Folder, [string]$Name, [string[]]$Lines) {
    $null = [System.IO.Directory]::CreateDirectory($Folder)
    $stub = Join-Path $Folder "$Name.ps1"
    Set-Content -LiteralPath $stub -Value $Lines
    if (-not $IsWindows) {
        & chmod +x $stub
    }
}

# Builds a repository whose build folder holds a copy of the script and a stub Use-PinnedNode.ps1 and whose frontend
# folder pins pnpm, and a folder of stub pnpm, npm and dotnet commands, each of which writes its call to a log. The pnpm
# on PATH reports the given version, and npm reports a global root that holds no pnpm. Returns the paths.
function New-Fixture([string]$Name, [string]$PnpmOnPathVersion) {
    $root = Join-Path $fixtureRoot $Name
    $build = Join-Path $root 'repo' 'build'
    $frontend = Join-Path $root 'repo' 'frontend'
    $stubs = Join-Path $root 'stubs'
    $npmPrefix = Join-Path $root 'npm-prefix'
    $npmRoot = Join-Path $npmPrefix 'lib' 'node_modules'
    $log = Join-Path $root 'calls.log'
    foreach ($folder in $build, $frontend, $npmRoot) {
        $null = [System.IO.Directory]::CreateDirectory($folder)
    }
    $installScript = Join-Path $build 'frontend-install.ps1'
    Copy-Item -LiteralPath (Resolve-Path -LiteralPath $script).Path -Destination $installScript
    Set-Content -LiteralPath (Join-Path $build 'Use-PinnedNode.ps1') -Value @(
        'param([string]$RepositoryRoot)'
        '$nodeVersion = ''v22.0.0'''
    )
    Set-Content -LiteralPath (Join-Path $frontend 'package.json') -Value "{ ""packageManager"": ""pnpm@$pinnedPnpm"" }"
    New-StubCommand $stubs 'pnpm' @(
        "Add-Content -LiteralPath '$log' -Value ('pnpm ' + (`$args -join ' '))"
        "if (`$args -contains '--version') { '$PnpmOnPathVersion' }"
        'exit 0'
    )
    New-StubCommand $stubs 'npm' @(
        "Add-Content -LiteralPath '$log' -Value ('npm ' + (`$args -join ' '))"
        "if (`$args[0] -eq 'root') { '$npmRoot' }"
        "if (`$args[0] -eq 'prefix') { '$npmPrefix' }"
        'exit 0'
    )
    New-StubCommand $stubs 'dotnet' @(
        "Add-Content -LiteralPath '$log' -Value ('dotnet ' + (`$args -join ' '))"
        'exit 0'
    )
    return @{
        Script = $installScript
        Stubs = $stubs
        CertDirectory = Join-Path $root 'dev-cert'
        Log = $log
    }
}

# Sets an environment variable of this process, or removes it when the value is $null. Passing $null straight to
# SetEnvironmentVariable doesn't remove it: PowerShell converts it to the empty string for the [string] parameter, so
# [NullString]::Value is what it takes.
function Set-EnvironmentValue([string]$Name, [AllowNull()][object]$Value) {
    if ($null -eq $Value) {
        [System.Environment]::SetEnvironmentVariable($Name, [NullString]::Value)
    }
    else {
        [System.Environment]::SetEnvironmentVariable($Name, [string]$Value)
    }
}

# Runs the fixture's copy of the script in a child pwsh whose PATH holds only the stubs and its own pwsh's folder, so no
# pnpm, npm or dotnet of this machine is found, and returns the exit code, the output with each whitespace run collapsed
# to one space, and the logged calls. The child inherits PATH and NCODE_DEV_CERT_DIR from this process, which restores
# them afterwards.
function Invoke-FrontendInstall([hashtable]$Fixture) {
    $childEnvironment = @{
        PATH = $Fixture.Stubs + [System.IO.Path]::PathSeparator + (Split-Path -Parent $pwshPath)
        NCODE_DEV_CERT_DIR = $Fixture.CertDirectory
    }
    $saved = @{}
    foreach ($name in $childEnvironment.Keys) {
        $saved[$name] = [System.Environment]::GetEnvironmentVariable($name)
    }
    try {
        foreach ($name in $childEnvironment.Keys) {
            Set-EnvironmentValue $name $childEnvironment[$name]
        }
        $output = (& $pwshPath -NoProfile -File $Fixture.Script 2>&1 | Out-String)
        $exitCode = $LASTEXITCODE
    }
    finally {
        foreach ($name in $saved.Keys) {
            Set-EnvironmentValue $name $saved[$name]
        }
    }
    $calls = if (Test-Path -LiteralPath $Fixture.Log) { @(Get-Content -LiteralPath $Fixture.Log) } else { @() }
    return @{ ExitCode = $exitCode; Output = $output -replace '\s+', ' '; Calls = $calls }
}

function Assert-Run([string]$Name, [hashtable]$Run, [string]$ExpectedText, [string[]]$ExpectedCalls,
    [string[]]$UnexpectedPrefixes) {
    if ($Run.ExitCode -ne 0) {
        throw "Test '$Name' expected exit code 0, got $($Run.ExitCode): $($Run.Output)"
    }
    if (-not $Run.Output.Contains($ExpectedText, [StringComparison]::Ordinal)) {
        throw "Test '$Name' expected the output to hold '$ExpectedText', got: $($Run.Output)"
    }
    foreach ($call in $ExpectedCalls) {
        if ($Run.Calls -cnotcontains $call) {
            throw "Test '$Name' expected the call '$call', got: $($Run.Calls -join '; ')"
        }
    }
    foreach ($prefix in $UnexpectedPrefixes) {
        $made = @($Run.Calls | Where-Object { $_.StartsWith($prefix, [StringComparison]::Ordinal) })
        if ($made.Count -gt 0) {
            throw "Test '$Name' expected no call that starts with '$prefix', got: $($made -join '; ')"
        }
    }
    $script:testCount++
    Write-Host "PASS: $Name"
}

try {
    $fixture = New-Fixture 'matching' $pinnedPnpm
    $run = Invoke-FrontendInstall $fixture
    Assert-Run 'a pnpm on PATH at the pinned version is used with no install' $run `
        "Using pnpm $pinnedPnpm from PATH." @($frozenInstall) @('npm ')

    $fixture = New-Fixture 'mismatched' '9.0.0'
    $run = Invoke-FrontendInstall $fixture
    Assert-Run 'a pnpm on PATH at another version takes the fallback that installs the pinned one' $run `
        "Installing pnpm $pinnedPnpm for Node v22.0.0..." @("npm install --global pnpm@$pinnedPnpm", $frozenInstall) @()

    Write-Host "$testCount frontend-install checks passed."
}
finally {
    if (Test-Path -LiteralPath $fixtureRoot) {
        Remove-Item -LiteralPath $fixtureRoot -Recurse -Force
    }
}
