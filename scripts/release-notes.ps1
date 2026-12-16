<#
.SYNOPSIS
  Writes the release notes of one version from CHANGELOG.md and CHANGELOG.zh-CN.md (English, then
  Simplified Chinese). Prints nothing and exits 1 when the version has no entry, so the caller can
  fall back to GitHub's generated notes.
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$OutFile
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$Version = $Version.TrimStart('v')

function Get-Section([string]$Path) {
    if (-not (Test-Path $Path)) { return $null }
    $lines = Get-Content $Path -Encoding utf8
    $start = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^##\s+\[?v?([^\]\s]+)\]?') {
            if ($start -ge 0) { return ($lines[$start..($i - 1)] -join "`n").Trim() }
            if ($Matches[1] -eq $Version) { $start = $i + 1 }
        }
    }
    if ($start -ge 0 -and $start -lt $lines.Count) { return ($lines[$start..($lines.Count - 1)] -join "`n").Trim() }
    return $null
}

$en = Get-Section (Join-Path $root 'CHANGELOG.md')
if (-not $en) { Write-Host "No CHANGELOG.md entry for $Version."; exit 1 }
$zh = Get-Section (Join-Path $root 'CHANGELOG.zh-CN.md')
$body = $en
if ($zh) { $body += "`n`n---`n`n$zh" }
Set-Content -Path $OutFile -Value $body -Encoding utf8
Write-Host "Release notes for $Version written to $OutFile."
exit 0
