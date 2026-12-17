<#
.SYNOPSIS
Mirrors to Gitee whatever GitHub release a channel points at, when Gitee is behind.

.DESCRIPTION
Run on a schedule from a machine in mainland China (deploy/gitee-mirror sets it up as a systemd
timer). For each channel it reads <channel>.json from GitHub's channel-<channel> release and from
Gitee's; when the versions differ it runs mirror-gitee.ps1 for GitHub's version. When they match it
does nothing but those two small downloads, so it can run every few minutes.

A failed mirror leaves Gitee behind, so the next run simply tries again: mirror-gitee.ps1 skips the
files already uploaded. GitHub is read anonymously (60 requests an hour per IP is plenty), the Gitee
token comes from GITEE_TOKEN as in mirror-gitee.ps1.
#>
param(
    [string]$GitHubRepository = 'AtomUICommunity/TermFold',
    [string]$GiteeRepository = $(if ($env:GITEE_REPO) { $env:GITEE_REPO } else { 'yuexiaobai/term-fold' }),
    # Preview is left out while its GitHub channel sits on an old 0.1.0 preview; add it back when previews resume.
    [string[]]$Channels = @('stable')
)
$ErrorActionPreference = 'Stop'

# The version a channel manifest names, or $null when the channel or the file does not exist.
function Get-ChannelVersion([string]$Url) {
    $json = & curl -fsSL --connect-timeout 20 --max-time 120 --retry 3 --retry-all-errors $Url 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $json) { return $null }
    try { ($json | Join-String | ConvertFrom-Json).version } catch { $null }
}

$failed = $false
foreach ($channel in $Channels) {
    $github = Get-ChannelVersion "https://github.com/$GitHubRepository/releases/download/channel-$channel/$channel.json"
    if (-not $github) { Write-Host "[$channel] no GitHub channel; skipped."; continue }
    $gitee = Get-ChannelVersion "https://gitee.com/$GiteeRepository/releases/download/channel-$channel/$channel.json"
    if ($gitee -eq $github) { Write-Host "[$channel] Gitee is at $github, as GitHub."; continue }

    Write-Host "[$channel] GitHub is at $github, Gitee at $(if ($gitee) { $gitee } else { 'nothing' }): mirroring $github."
    try { & (Join-Path $PSScriptRoot 'mirror-gitee.ps1') -Version $github -GitHubRepository $GitHubRepository -GiteeRepository $GiteeRepository }
    catch { Write-Host "[$channel] mirroring $github failed: $_"; $failed = $true }
}
if ($failed) { exit 1 }
