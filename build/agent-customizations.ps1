#!/usr/bin/env pwsh
#requires -version 7

<#
.SYNOPSIS
    Checks that Local prompts and Copilot skills expose the same workflows.
.PARAMETER Root
    Repository root. Defaults to the parent of this script's directory.
#>
[CmdletBinding()]
param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot)
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Read-Customization([string]$Path, [string]$Content = $null) {
    if ([string]::IsNullOrEmpty($Content)) {
        $Content = [System.IO.File]::ReadAllText($Path)
    }
    $text = $Content.Replace("`r`n", "`n")
    $match = [regex]::Match($text, '\A---\n(?<header>.*?)\n---\n(?<body>[\s\S]*)\z', 'Singleline')
    if (-not $match.Success) {
        throw "${Path}: expected a YAML header bounded by --- lines."
    }

    $metadata = @{}
    foreach ($line in $match.Groups['header'].Value.Split("`n")) {
        if ([string]::IsNullOrWhiteSpace($line)) {
            continue
        }
        $field = [regex]::Match($line, '^(?<key>[a-z][a-z0-9-]*):[ \t]*(?<value>.+?)\s*$')
        if (-not $field.Success) {
            throw "${Path}: invalid scalar metadata line '$line'."
        }
        $key = $field.Groups['key'].Value
        $value = $field.Groups['value'].Value
        if ($metadata.ContainsKey($key)) {
            throw "${Path}: duplicate metadata field '$key'."
        }
        if ($value.StartsWith('"')) {
            if ($value -notmatch '^"(?:[^"\\]|\\["\\/bfnrt]|\\u[0-9a-fA-F]{4})*"$') {
                throw "${Path}: invalid quoted metadata field '$key'."
            }
            $value = [System.Text.Json.JsonSerializer]::Deserialize[string]($value)
        }
        elseif ($value.StartsWith("'")) {
            if ($value -notmatch "^'(?:[^']|'')*'$") {
                throw "${Path}: invalid quoted metadata field '$key'."
            }
            $value = $value.Substring(1, $value.Length - 2).Replace("''", "'")
        }
        elseif ($value -match '[:#\[\]{}>|]' -or $value -in @('-', '?', '!', '&', '*')) {
            throw "${Path}: unsupported scalar metadata field '$key'; quote scalar values."
        }
        $metadata[$key] = $value
    }

    if (-not $metadata.ContainsKey('description') -or [string]::IsNullOrWhiteSpace($metadata['description'])) {
        throw "${Path}: description must not be blank."
    }
    $body = $match.Groups['body'].Value.Trim()
    if ([string]::IsNullOrWhiteSpace($body)) {
        throw "${Path}: workflow body must not be blank."
    }
    return [pscustomobject]@{ Metadata = $metadata; Body = $body }
}

# A skill split into parts (project-template ADR-0906) opens with a note and a list of its parts, and a line that names
# a part stands where the part's text was. Returns the skill's text with each part back in place and the note and the
# list dropped, so it compares with the prompt as an unsplit skill does.
function Join-SkillPart([string]$SkillPath) {
    $text = [System.IO.File]::ReadAllText($SkillPath).Replace("`r`n", "`n")
    $references = Join-Path (Split-Path -Parent $SkillPath) 'references'
    if (-not (Test-Path -LiteralPath $references -PathType Container)) {
        return $text
    }

    $note = 'This command is in parts. Read this file whole first, then each part the list below names, whole, from the ' +
        '`references/` folder beside this file, when its case applies and before you act on that case:'
    $lines = $text.Split("`n")
    $close = [Array]::IndexOf($lines, '---', 1)
    if ($lines[0] -cne '---' -or $close -lt 1 -or $lines[$close + 1] -cne $note -or $lines[$close + 2] -cne '') {
        throw "${SkillPath}: a skill with a references folder must open with the note on its parts."
    }

    $listItem = '^- `references/(?<name>[a-z0-9]+(?:-[a-z0-9]+)*)\.md`: (?<case>.+)\z'
    $pointers = @{}
    $index = $close + 3
    while ($index -lt $lines.Count -and $lines[$index] -cmatch $listItem) {
        if (@($pointers.Values) -ccontains $Matches['name']) {
            throw "${SkillPath}: the list of parts names '$($Matches['name'])' more than once."
        }
        $pointer = "The text of this section is in ``references/$($Matches['name']).md``: read that part $($Matches['case'])."
        $pointers[$pointer] = $Matches['name']
        $index++
    }
    if ($pointers.Count -eq 0 -or $index + 1 -ge $lines.Count -or $lines[$index] -cne '') {
        throw "${SkillPath}: the note on its parts must be followed by a list of parts and a blank line."
    }

    $listed = @($pointers.Values | ForEach-Object { "$_.md" })
    $unlisted = @(
        Get-ChildItem -LiteralPath $references -Force |
            Where-Object { $_.Name -cnotin $listed } |
            ForEach-Object Name
    )
    if ($unlisted.Count -gt 0) {
        throw "${SkillPath}: references holds $($unlisted -join ', '), which the list of parts does not name."
    }

    $uses = @{}
    $joined = @(
        $lines[0..$close]
        foreach ($line in $lines[($index + 1)..($lines.Count - 1)]) {
            if (-not $pointers.ContainsKey($line)) {
                $line
                continue
            }
            $name = $pointers[$line]
            $uses[$name] = 1 + [int]$uses[$name]
            $partPath = Join-Path $references "$name.md"
            if (-not (Test-Path -LiteralPath $partPath -PathType Leaf)) {
                throw "${SkillPath}: the part '$name' has no file in references."
            }
            [System.IO.File]::ReadAllText($partPath).Replace("`r`n", "`n").TrimEnd("`n")
        }
    )
    $wrongUse = @($pointers.Values | Where-Object { $uses[$_] -ne 1 })
    if ($wrongUse.Count -gt 0) {
        throw "${SkillPath}: a line must name each of these parts exactly once where its text stood: $($wrongUse -join ', ')."
    }
    return $joined -join "`n"
}

function Convert-PromptBody([string]$Body) {
    $bodyWithArguments = [regex]::Replace($Body, '\$\{input:details:[^}\r\n]+\}', 'the request given after the command name')
    $fenceCharacter = ''
    $fenceLength = 0
    $lines = foreach ($line in $bodyWithArguments.Split("`n")) {
        $fence = [regex]::Match($line, '^\s*(?<marker>`{3,}|~{3,})')
        if ($fence.Success) {
            $marker = $fence.Groups['marker'].Value
            if ($fenceCharacter -eq '') {
                $fenceCharacter = $marker.Substring(0, 1)
                $fenceLength = $marker.Length
            }
            elseif ($marker.StartsWith($fenceCharacter) -and $marker.Length -ge $fenceLength -and
                $line -match '^\s*(`+|~+)\s*$') {
                $fenceCharacter = ''
            }
            $line
        }
        elseif ($fenceCharacter -ne '') {
            $line
        }
        else {
            # Protect inline code; only real relative Markdown link targets change depth.
            [regex]::Replace($line, '(?<code>`+).*?\k<code>|\]\((?<target>\.\.?/[^\s)]+)\)', {
                param($link)
                if ($link.Groups['target'].Success) {
                    return '](../' + $link.Groups['target'].Value + ')'
                }
                return $link.Value
            })
        }
    }
    return $lines -join "`n"
}

$promptDirectory = Join-Path $Root '.github\prompts'
$skillDirectory = Join-Path $Root '.github\skills'
$problems = [System.Collections.Generic.List[string]]::new()
$prompts = @()
$skills = @()
if (Test-Path -LiteralPath $promptDirectory -PathType Container) {
    $prompts = @(Get-ChildItem -LiteralPath $promptDirectory -Filter '*.prompt.md' -File)
}
if (Test-Path -LiteralPath $skillDirectory -PathType Container) {
    $skills = @(Get-ChildItem -LiteralPath $skillDirectory -Directory)
}
if ($prompts.Count -eq 0) {
    $problems.Add("${promptDirectory}: expected at least one prompt/skill pair.")
}

$promptNames = @($prompts | ForEach-Object { $_.Name -creplace '\.prompt\.md$', '' })
foreach ($directory in $skills) {
    if ($directory.Name -cnotin $promptNames) {
        $problems.Add("$($directory.FullName): missing matching prompt '$($directory.Name).prompt.md'.")
    }
}

$pairCount = 0
foreach ($promptFile in $prompts) {
    $name = $promptFile.Name -creplace '\.prompt\.md$', ''
    $skillPath = Join-Path $skillDirectory "$name\SKILL.md"
    if (-not (Test-Path -LiteralPath $skillPath -PathType Leaf)) {
        $problems.Add("${skillPath}: missing matching skill for '$($promptFile.FullName)'.")
        continue
    }
    try {
        $prompt = Read-Customization $promptFile.FullName
        $skill = Read-Customization $skillPath (Join-SkillPart $skillPath)
        if (-not $skill.Metadata.ContainsKey('name') -or $skill.Metadata['name'] -cne $name) {
            $problems.Add("${skillPath}: skill name must equal '$name'.")
        }
        foreach ($key in @('agent', 'model', 'tools', 'disable-model-invocation', 'user-invocable')) {
            if ($skill.Metadata.ContainsKey($key)) {
                $problems.Add("${skillPath}: unsupported skill field '$key' in the dual-runtime contract.")
            }
        }
        if ($prompt.Metadata['description'] -cne $skill.Metadata['description']) {
            $problems.Add("${skillPath}: description differs from '$($promptFile.FullName)'.")
        }
        $expectedBody = Convert-PromptBody $prompt.Body
        if ($expectedBody -cne $skill.Body) {
            $problems.Add("${skillPath}: workflow body differs from '$($promptFile.FullName)' after argument/link adaptation.")
        }
        $pairCount++
    }
    catch {
        $problems.Add($_.Exception.Message)
    }
}

if ($problems.Count -gt 0) {
    throw "Agent customization validation failed:`n$($problems -join "`n")"
}
Write-Host "Agent customizations: PASSED ($pairCount prompt/skill pairs)."
