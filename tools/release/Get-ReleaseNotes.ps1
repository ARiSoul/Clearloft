<#
.SYNOPSIS
    Writes the CHANGELOG.md section of one version to a Markdown file, for the release notes.

.DESCRIPTION
    Takes everything under "## [<Version>]" up to the next "## [" heading or the link
    references at the end. Fails if the version has no section, so a release cannot go out
    without notes.

.EXAMPLE
    .\tools\release\Get-ReleaseNotes.ps1 -Version 0.1.3 -Output artifacts\release-notes.md
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Version,

    [Parameter(Mandatory)]
    [string] $Output,

    [string] $Changelog = (Join-Path $PSScriptRoot '..\..\CHANGELOG.md')
)

$ErrorActionPreference = 'Stop'
$lines = Get-Content $Changelog -Encoding UTF8
$heading = "## [$Version]"
$start = [Array]::FindIndex([string[]]$lines, [Predicate[string]] { param($line) $line.StartsWith($heading) })
if ($start -lt 0) {
    throw "CHANGELOG.md has no section '$heading'."
}

$notes = [System.Collections.Generic.List[string]]::new()
for ($i = $start + 1; $i -lt $lines.Count; $i++) {
    $line = $lines[$i]
    if ($line.StartsWith('## [') -or $line -match '^\[[^\]]+\]:\s') {
        break
    }

    $notes.Add($line)
}

$text = ($notes -join "`n").Trim()
if (-not $text) {
    throw "The section '$heading' of CHANGELOG.md is empty."
}

$folder = Split-Path $Output -Parent
if ($folder) {
    New-Item -ItemType Directory -Force $folder | Out-Null
}

[System.IO.File]::WriteAllText($Output, $text + "`n", [System.Text.UTF8Encoding]::new($false))
Write-Host "Release notes for $Version written to $Output"
