#requires -Version 7

<#
.SYNOPSIS
    Functions the conformance scripts share; dot-source it (`. "$PSScriptRoot/ConformanceHelpers.ps1"`).
#>

function ConvertTo-Base64Url([byte[]] $Bytes) {
    # Base64url without padding (RFC 4648 §5), the encoding of the development secret files and of JSON Web Keys.
    return [Convert]::ToBase64String($Bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

function Expand-ConfigTemplate([string] $TemplateText, [System.Collections.IDictionary] $Tokens) {
    # Replace each {{token}} with its JSON-escaped value; the template quotes every token, so the result stays JSON. A
    # token the caller does not supply would reach the suite as literal text, so any that remains fails the expansion.
    $text = $TemplateText
    foreach ($token in $Tokens.GetEnumerator()) {
        $text = $text.Replace("{{$($token.Key)}}", [System.Text.Json.JsonEncodedText]::Encode($token.Value).ToString())
    }
    $remaining = @([regex]::Matches($text, '\{\{[^{}]*\}\}') | ForEach-Object Value | Select-Object -Unique)
    if ($remaining.Count -gt 0) {
        throw "The configuration template has tokens that were not supplied: $($remaining -join ', ')."
    }
    return $text
}

function Get-HostsEntryCommand([string] $HostName, [bool] $OnWindows) {
    # The one command that adds the loopback entry for a name the harness resolves, to the platform's hosts file.
    if ($OnWindows) {
        return 'Add-Content -Path "$env:SystemRoot\System32\drivers\etc\hosts" -Value ''127.0.0.1  ' + $HostName +
        ''' (in an elevated PowerShell)'
    }
    return "echo '127.0.0.1  $HostName' | sudo tee -a /etc/hosts"
}

function Get-PythonCommand {
    # The first of 'python' and 'python3' that runs Python 3, or $null. Debian and Ubuntu name it python3, and
    # Windows' Microsoft Store 'python' alias is on PATH but fails when run, so each is run rather than trusted.
    foreach ($name in 'python', 'python3') {
        if (-not (Get-Command $name -CommandType Application -ErrorAction Ignore)) { continue }
        $version = try { & $name --version 2>&1 } catch { $null }
        $global:LASTEXITCODE = 0
        if ("$version" -match '^Python 3\.') { return $name }
    }
    return $null
}

function Get-SuiteComposeArguments([string] $SuiteComposeFile, [string] $OverrideFile) {
    # The suite's prebuilt compose file, then the harness's override that maps host.docker.internal to the Docker
    # host in the suite's containers (docker-compose.host-gateway.yml).
    return @('-f', $SuiteComposeFile, '-f', $OverrideFile)
}
