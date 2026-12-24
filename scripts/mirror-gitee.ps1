<#
.SYNOPSIS
Mirrors one GitHub release's packages to the Gitee release mirror.

.DESCRIPTION
Run it from a machine in mainland China: uploads from GitHub-hosted runners to Gitee crawl at
10-15 KB/s (see docs/gitee-mirror-plan.md). The Gitee repository carries packages only, never
source: every tag points at one README-only commit whose hash is the same on every run.

Mirrored: the Windows zip that self-update downloads, the macOS dmg and tar.gz (people in mainland
China download them by hand), their checksums and the manifests. macOS packages are kept on Gitee
for the newest $KeepMacReleases versions only; older versions lose theirs. Every package (Windows zip
included) stays only on the newest $KeepReleases versions, the version being mirrored and the versions the
Gitee channels serve. The repository's attachment quota is 1 GB, so pruning also runs before uploading.

Re-running is safe. Packages already on the Gitee release are skipped, so a re-run only uploads
what is missing. -ListMissing only prints the mirrored GitHub assets the Gitee release lacks (the
macOS packages join a GitHub release after its channel moves, so a version can be half mirrored). Manifests go last, after every package is up, so a manifest never names a file
that is not there. The Gitee channel release is only moved when the GitHub channel already
points at this version, so mirroring an old version never rolls the channel back.

Needs: pwsh 7, git and curl; aria2c, when installed, downloads from GitHub over parallel connections. GitHub is read through its public API, anonymously or with GH_TOKEN
when set (a higher rate limit). The Gitee personal access
token is read from the GITEE_TOKEN environment variable, never from a parameter, so it stays
out of shell history.

.EXAMPLE
$env:GITEE_TOKEN = '<token>'
./scripts/mirror-gitee.ps1                 # the version in version.json
./scripts/mirror-gitee.ps1 -Version 0.2.51
./scripts/mirror-gitee.ps1 -Version 0.2.60 -ListMissing
./scripts/mirror-gitee.ps1 -Version 0.3.3 -PruneOnly -DryRun   # what the cleanup would delete
#>
param(
    [string]$Version,
    [string]$GitHubRepository = 'AtomUICommunity/TermFold',
    [string]$GiteeRepository = $(if ($env:GITEE_REPO) { $env:GITEE_REPO } else { 'yuexiaobai/term-fold' }),
    [int]$UploadTimeoutSeconds = 1800,
    [int]$Attempts = 4,
    [int]$KeepMacReleases = 2,
    [int]$KeepReleases = 3,
    [switch]$ListMissing,
    # Only remove old versions' packages from Gitee, with -DryRun only print what would go.
    [switch]$PruneOnly,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$token = $env:GITEE_TOKEN
if (-not $token) { throw 'Set the GITEE_TOKEN environment variable to a Gitee personal access token.' }
if (-not $Version) { $Version = (Get-Content (Join-Path $root 'version.json') -Raw | ConvertFrom-Json).version }
$Version = $Version.TrimStart('v')
$tag = "v$Version"
$channel = if ($Version -match '-preview\.') { 'preview' } else { 'stable' }
$api = "https://gitee.com/api/v5/repos/$GiteeRepository"

# The GitHub release API, anonymous for a public repository; GH_TOKEN (set in Actions) only raises the rate limit.
function Invoke-GitHub([string]$Path) {
    $headers = @{ Accept = 'application/vnd.github+json'; 'User-Agent' = 'termfold-mirror' }
    if ($env:GH_TOKEN) { $headers.Authorization = "Bearer $env:GH_TOKEN" }
    try { Invoke-RestMethod -Uri "https://api.github.com/repos/$GitHubRepository/$Path" -Headers $headers -TimeoutSec 60 }
    catch { if ($_.Exception.Response.StatusCode.value__ -eq 404) { $null } else { throw } }
}

# Keeps the token out of anything that gets printed.
function Hide-Token([string]$Text) { if ($Text) { $Text.Replace($token, '***') } else { $Text } }

function Invoke-Gitee {
    param([string]$Method = 'Get', [string]$Uri, [hashtable]$Form, [int]$TimeoutSec = 60)
    $sep = if ($Uri.Contains('?')) { '&' } else { '?' }
    $params = @{ Method = $Method; Uri = "$Uri${sep}access_token=$token"; TimeoutSec = $TimeoutSec }
    # Gitee reads plain fields only from an urlencoded body: it reports every field of a PowerShell
    # multipart form as missing. Multipart is used only when a file is attached.
    if ($Form) {
        if ($Form.Values | Where-Object { $_ -is [IO.FileInfo] }) { $params.Form = $Form }
        else { $params.Body = $Form; $params.ContentType = 'application/x-www-form-urlencoded' }
    }
    try { Invoke-RestMethod @params }
    catch {
        $status = $_.Exception.Response.StatusCode.value__
        if ($Method -eq 'Get' -and $status -eq 404) { return $null }
        # Gitee explains a 400 in the response body (e.g. a tag it has not indexed yet); show it.
        $detail = if ($_.ErrorDetails -and $_.ErrorDetails.Message) { " $($_.ErrorDetails.Message)" } else { '' }
        throw "Gitee $Method $($Uri.Split('?')[0]) failed: $(Hide-Token ($_.Exception.Message + $detail))"
    }
}

$work = Join-Path ([IO.Path]::GetTempPath()) "termfold-gitee-$Version-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
New-Item -ItemType Directory $work | Out-Null
try {
    # 1. From the GitHub release: the win-x64 zip that self-update downloads (clients from 0.2.54 fetch
    # only that from Gitee), the macOS packages, their checksums and the manifests. The setup exe and
    # the Linux packages stay on GitHub only. Uploaded from mainland China a 39 MB dmg takes ~100 s;
    # from GitHub's runners it took ~30 minutes, which is why this runs on a server there.
    # Downloads from GitHub drop mid-file on mainland networks, so fetch each asset with curl, resuming
    # (-C -) from where the last try stopped until the size matches. curl honours HTTPS_PROXY.
    $patterns = '*win-x64.zip', '*win-x64.zip.sha256', '*.json'
    $macPatterns = '*-osx-*.dmg', '*-osx-*.dmg.sha256', '*-osx-*.tar.gz', '*-osx-*.tar.gz.sha256'
    $patterns += $macPatterns
    # Old versions' packages go before anything is uploaded: Gitee refuses an upload once the repository's
    # 1 GB attachment quota is full, and a cleanup after a successful mirror would then never run.
    function Remove-OldPackages {
        $sink = if ($IsWindows) { 'NUL' } else { '/dev/null' }
        $curl = if ($IsWindows) { 'curl.exe' } else { 'curl' }
        # Never strip what clients are sent to right now, nor the version being mirrored.
        $protected = @("v$Version")
        foreach ($c in 'stable', 'preview') {
            try { $served = (Invoke-RestMethod "https://gitee.com/$GiteeRepository/releases/download/channel-$c/$c.json" -TimeoutSec 60).version }
            catch { $served = $null }
            if ($served) { $protected += "v$served" }
        }
        # Newest first by version number (a preview before its release), so mirroring an old version never
        # strips a newer one.
        $versionTags = @(@(Invoke-Gitee -Uri "$api/releases?per_page=100") | ForEach-Object { $_ } |
            Where-Object { $_.tag_name -match '^v\d+\.\d+\.\d+' } |
            Sort-Object @{ Expression = { [version]([regex]::Match($_.tag_name, '\d+\.\d+\.\d+').Value) }; Descending = $true },
                @{ Expression = { $_.tag_name -notmatch '-' }; Descending = $true })
        $cfg = Join-Path $work 'curl-token-prune.cfg'
        $rank = 0
        foreach ($old in $versionTags) {
            $rank++
            $keepAll = $rank -le $KeepReleases -or $old.tag_name -in $protected
            $keepMac = $rank -le $KeepMacReleases -or $old.tag_name -in $protected
            if ($keepAll -and $keepMac) { continue }
            foreach ($file in @(@(Invoke-Gitee -Uri "$api/releases/$($old.id)/attach_files?per_page=100") | ForEach-Object { $_ } |
                    Where-Object { $_.name -notlike '*.json' })) {
                $isMac = [bool]$macPatterns.Where({ $file.name -like $_ }).Count
                if ($keepAll -and -not $isMac) { continue }
                Set-Content -Path $cfg -Value "url = `"$api/releases/$($old.id)/attach_files/$($file.id)?access_token=$token`"" -NoNewline
                $code = if ($DryRun) { 'not sent (-DryRun)' } else { & $curl -sS -o $sink -w '%{http_code}' -X DELETE -K $cfg 2>&1 }
                $why = if ($keepAll) { "macOS kept for the newest $KeepMacReleases" } else { "packages kept for the newest $KeepReleases" }
                Write-Host "Removed $($file.name) from Gitee $($old.tag_name) ($why): HTTP $(Hide-Token "$code")"
            }
        }
        Remove-Item $cfg -ErrorAction SilentlyContinue
    }

    if ($PruneOnly) { Remove-OldPackages; return }
    $packageDir = Join-Path $work 'packages'
    $aria2 = (Get-Command aria2c -ErrorAction SilentlyContinue)?.Source
    New-Item -ItemType Directory $packageDir | Out-Null
    $release = Invoke-GitHub "releases/tags/$tag"
    if (-not $release) { throw "GitHub release $tag was not found." }
    $assets = @($release.assets | Where-Object { $n = $_.name; $patterns.Where({ $n -like $_ }).Count })
    if ($ListMissing) {
        $existing = Invoke-Gitee -Uri "$api/releases/tags/$tag"
        $have = if ($existing -and $existing.id) {
            @(@(Invoke-Gitee -Uri "$api/releases/$($existing.id)/attach_files?per_page=100") | ForEach-Object { $_ } | ForEach-Object name)
        } else { @() }
        $assets | Where-Object { $_.name -notin $have } | ForEach-Object name
        return
    }
    Write-Host "Downloading $($assets.Count) $tag assets from GitHub ($GitHubRepository)..."
    foreach ($asset in $assets) {
        $target = Join-Path $packageDir $asset.name
        for ($try = 1; ; $try++) {
            if ($aria2) {
                # One connection from mainland China to GitHub's downloads runs at ~10 KB/s; sixteen
                # in parallel reach ~150 KB/s. aria2 resumes from its .aria2 control file.
                & $aria2 -q -x16 -s16 -k1M --file-allocation=none --max-tries=5 --retry-wait=5 --connect-timeout=30 `
                    -d $packageDir -o $asset.name $asset.browser_download_url
            }
            else { & curl -fsSL --connect-timeout 30 --retry 3 --retry-all-errors -C - -o $target $asset.browser_download_url }
            if ((Test-Path $target) -and (Get-Item $target).Length -eq $asset.size) { break }
            if ($try -ge 10) { throw "Could not download $($asset.name) from GitHub after $try tries." }
            Write-Host "  $($asset.name): $((Get-Item $target -ErrorAction SilentlyContinue).Length ?? 0)/$($asset.size) bytes, resuming..."
            Start-Sleep -Seconds 5
        }
        Write-Host "  $($asset.name) ($('{0:N1}' -f ($asset.size / 1MB)) MB)"
    }
    $all = @(Get-ChildItem $packageDir -File)
    $packages = @($all | Where-Object Extension -ne '.json' | Sort-Object Length)
    $manifests = @($all | Where-Object Extension -eq '.json')
    if (-not $packages) { throw "No packages found on GitHub release $tag." }

    # 2. Mirror the channel only if GitHub's channel already points at this version.
    $channelDir = Join-Path $work 'channel'
    New-Item -ItemType Directory $channelDir | Out-Null
    # A stable release also moves GitHub's preview channel (release.yml), so both are checked for one.
    $advancedManifests = [ordered]@{}
    foreach ($c in $(if ($channel -eq 'stable') { 'stable', 'preview' } else { , 'preview' })) {
        $channelManifest = Join-Path $channelDir "$c.json"
        & curl -fsSL --connect-timeout 30 --retry 3 --retry-all-errors -o $channelManifest `
            "https://github.com/$GitHubRepository/releases/download/channel-$c/$c.json" 2>$null
        $channelAdvanced = (Test-Path $channelManifest) -and ((Get-Content $channelManifest -Raw | ConvertFrom-Json).version -eq $Version)
        if ($channelAdvanced) { $advancedManifests[$c] = $channelManifest }
        Write-Host "GitHub channel $c $(if ($channelAdvanced) { "is at $Version; Gitee channel will follow." } else { "is not at $Version; Gitee channel stays as is." })"
    }

    # 3. Tags on Gitee point at one fixed README-only commit; the Releases API needs them to exist.
    $user = (Invoke-Gitee -Uri 'https://gitee.com/api/v5/user').login
    if (-not $user) { throw 'GITEE_TOKEN was rejected by Gitee.' }
    $repoInfo = Invoke-Gitee -Uri $api
    if (-not $repoInfo) { throw "Gitee repository $GiteeRepository was not found." }
    $branch = if ($repoInfo.default_branch) { $repoInfo.default_branch } else { 'master' }

    $mirror = Join-Path $work 'mirror'
    git init -q $mirror
    @(
        '# TermFold release mirror'
        ''
        'This repository only hosts TermFold release packages for faster downloads in mainland China.'
        "Download them from the Releases page. Source code lives on GitHub: https://github.com/$GitHubRepository"
    ) | ForEach-Object { "$_`n" } | Join-String | ForEach-Object {
        # LF and no BOM on every OS, so the commit hash is the same wherever the script runs.
        [IO.File]::WriteAllText((Join-Path $mirror 'README.md'), $_, [Text.UTF8Encoding]::new($false))
    }
    git -C $mirror -c core.autocrlf=false add README.md
    $tree = git -C $mirror write-tree
    $identity = @{
        GIT_AUTHOR_NAME = 'TermFold Release'; GIT_AUTHOR_EMAIL = 'release@termfold.invalid'
        GIT_COMMITTER_NAME = 'TermFold Release'; GIT_COMMITTER_EMAIL = 'release@termfold.invalid'
        GIT_AUTHOR_DATE = '2026-01-01T00:00:00Z'; GIT_COMMITTER_DATE = '2026-01-01T00:00:00Z'
    }
    # The token travels in an environment-provided header, not in the remote URL on the command line.
    $basic = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("${user}:$token"))
    $identity += @{ GIT_CONFIG_COUNT = '1'; GIT_CONFIG_KEY_0 = 'http.extraHeader'; GIT_CONFIG_VALUE_0 = "Authorization: Basic $basic" }
    $saved = @{}
    foreach ($k in $identity.Keys) { $saved[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $identity[$k]) }
    try {
        $commit = (git -C $mirror commit-tree $tree -m 'Release mirror').Trim()
        $remote = "https://gitee.com/$GiteeRepository.git"
        $refs = @("${commit}:refs/heads/$branch", "${commit}:refs/tags/$tag")
        foreach ($c in $advancedManifests.Keys) { $refs += "${commit}:refs/tags/channel-$c" }
        git -C $mirror push -q --force $remote @refs
        if ($LASTEXITCODE -ne 0) { throw 'Pushing the mirror tags to Gitee failed.' }
    } finally {
        foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) }
    }

    function Get-GiteeRelease([string]$RelTag, [string]$Name, [string]$Body, [bool]$Prerelease) {
        $rel = Invoke-Gitee -Uri "$api/releases/tags/$RelTag"
        if (-not $rel -or -not $rel.id) {
            # A tag pushed a moment ago may not be visible to the Releases API yet: retry before giving up.
            for ($try = 1; ; $try++) {
                try {
                    $rel = Invoke-Gitee -Method Post -Uri "$api/releases" -Form @{
                        tag_name = $RelTag; target_commitish = $branch; name = $Name; body = $Body
                        prerelease = $Prerelease.ToString().ToLowerInvariant()
                    }
                    break
                } catch {
                    if ($try -ge 5) { throw }
                    Write-Host "Creating Gitee release $RelTag failed (attempt $try): $($_.Exception.Message); retrying in $(10 * $try)s"
                    Start-Sleep -Seconds (10 * $try)
                    $rel = Invoke-Gitee -Uri "$api/releases/tags/$RelTag"
                    if ($rel -and $rel.id) { break }
                }
            }
        }
        if (-not $rel.id) { throw "Could not create or find Gitee release $RelTag." }
        $rel.id
    }

    # Uploads one file. Packages already present are skipped (a version's packages never change);
    # a manifest is replaced, new one first, so it is never missing.
    # Gitee serves the OLDEST of several same-named attachments, so a replaced manifest only takes
    # effect once every older copy is gone. Keeps the newest (highest id), deletes the rest, and fails
    # loudly if any copy survives -- a silent failure here once pinned the channel at 0.2.50.
    function Remove-OlderDuplicates([string]$ReleaseId, [string]$Name) {
        $all = @(@(Invoke-Gitee -Uri "$api/releases/$ReleaseId/attach_files?per_page=100") | ForEach-Object { $_ } |
            Where-Object { $_.name -eq $Name } | Sort-Object { [long]$_.id })
        if ($all.Count -le 1) { return }
        $curl = if ($IsWindows) { 'curl.exe' } else { 'curl' }
        $sink = if ($IsWindows) { 'NUL' } else { '/dev/null' }
        $cfg = Join-Path $work 'curl-token-del.cfg'
        foreach ($old in $all[0..($all.Count - 2)]) {
            # The URL, token included, goes through a config file so the token never shows in a process list.
            Set-Content -Path $cfg -Value "url = `"$api/releases/$ReleaseId/attach_files/$($old.id)?access_token=$token`"" -NoNewline
            $code = & $curl -sS -o $sink -w '%{http_code}' -X DELETE -K $cfg 2>&1
            Write-Host "Deleted older $Name (id $($old.id)): HTTP $(Hide-Token "$code")"
        }
        Remove-Item $cfg -ErrorAction SilentlyContinue
        $left = @(@(Invoke-Gitee -Uri "$api/releases/$ReleaseId/attach_files?per_page=100") | ForEach-Object { $_ } | Where-Object { $_.name -eq $Name })
        if ($left.Count -ne 1) { throw "Gitee still has $($left.Count) copies of $Name in release $ReleaseId." }
    }

    function Invoke-CurlUpload([string]$ReleaseId, [IO.FileInfo]$File, [string]$ConfigPath, [string]$ResponsePath) {
        $curl = if ($IsWindows) { 'curl.exe' } else { 'curl' }
        $psi = [Diagnostics.ProcessStartInfo]::new($curl)
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        foreach ($arg in @(
            '-S', '--fail-with-body', '-o', $ResponsePath,
            '-X', 'POST', "$api/releases/$ReleaseId/attach_files",
            '-K', $ConfigPath, '-F', "file=@$($File.FullName)",
            '--max-time', "$UploadTimeoutSeconds",
            '--speed-limit', '1024', '--speed-time', '120', '-H', 'Expect:'
        )) { [void]$psi.ArgumentList.Add($arg) }

        $proc = [Diagnostics.Process]::Start($psi)
        $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
        $errLines = [Collections.Generic.List[string]]::new()
        $buf = [Text.StringBuilder]::new()
        $lastLog = [Diagnostics.Stopwatch]::StartNew()
        $lastPct = -1

        $reader = $proc.StandardError
        $charBuf = New-Object char[] 512
        while ($true) {
            $n = $reader.Read($charBuf, 0, $charBuf.Length)
            if ($n -le 0) { break }
            for ($i = 0; $i -lt $n; $i++) {
                $ch = $charBuf[$i]
                if ($ch -eq "`r" -or $ch -eq "`n") {
                    if ($buf.Length -gt 0) {
                        $line = $buf.ToString()
                        [void]$buf.Clear()
                        if ($line -match '^\s*(\d{1,3})\s+\S+\s+\d+\s+\S+\s+\d+\s+\S+\s+\S+\s+\S+\s+\S+\s+\S+\s+(\S+)\s+(\S+)\s*$') {
                            $pct = [int]$Matches[1]
                            $eta = $Matches[2]
                            $curSpeed = $Matches[3]
                            if ($lastLog.Elapsed.TotalSeconds -ge 15 -or ($pct -eq 100 -and $lastPct -lt 100)) {
                                Write-Host ("  {0}: {1}% (speed {2}/s, ETA {3})" -f $File.Name, $pct, $curSpeed, $eta)
                                $lastLog.Restart()
                                $lastPct = $pct
                            }
                        } elseif ($line -notmatch '^\s*%\s+Total\s+' -and $line -notmatch '^\s*Dload\s+Upload\s+') {
                            $errLines.Add($line)
                        }
                    }
                } else {
                    [void]$buf.Append($ch)
                }
            }
        }
        $proc.WaitForExit()
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        if ($proc.ExitCode -ne 0) {
            $body = if (Test-Path $ResponsePath) { Get-Content $ResponsePath -Raw -ErrorAction SilentlyContinue } else { '' }
            $detail = (($errLines + @($stdout, $body)) | Where-Object { $_ }) -join ' '
            throw "curl exit $($proc.ExitCode): $(Hide-Token $detail)"
        }
    }

    function Send-GiteeFile([string]$ReleaseId, [IO.FileInfo]$File) {
        $existing = @(@(Invoke-Gitee -Uri "$api/releases/$ReleaseId/attach_files?per_page=100") | ForEach-Object { $_ } | Where-Object { $_.name -eq $File.Name })
        if ($existing -and $File.Extension -ne '.json') { Write-Host "$($File.Name) already on Gitee; skipping."; return }
        for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
            $size = '{0:N1} MB' -f ($File.Length / 1MB)
            Write-Host "Uploading $($File.Name) ($size), attempt $attempt..."
            $watch = [Diagnostics.Stopwatch]::StartNew()
            $cfg = Join-Path $work 'curl-token.cfg'
            $respFile = Join-Path $work 'curl-resp.txt'
            try {
                # curl, as the bash mirror that worked used: Gitee rejects PowerShell's multipart encoding.
                # The token is passed through a curl config file so it never shows in a process list.
                Set-Content -Path $cfg -Value "form = `"access_token=$token`"" -NoNewline
                Invoke-CurlUpload $ReleaseId $File $cfg $respFile
                $speed = $File.Length / 1KB / [Math]::Max($watch.Elapsed.TotalSeconds, 0.001)
                Write-Host ("Uploaded {0} in {1:N0}s ({2:N0} KB/s)." -f $File.Name, $watch.Elapsed.TotalSeconds, $speed)
                Remove-OlderDuplicates $ReleaseId $File.Name
                return
            } catch {
                Write-Warning $_.Exception.Message
                if ($attempt -lt $Attempts) { Start-Sleep -Seconds (15 * $attempt) }
            } finally {
                Remove-Item $cfg, $respFile -ErrorAction SilentlyContinue
            }
        }
        throw "Failed to upload $($File.Name) to Gitee after $Attempts attempts. Re-run to resume."
    }

    # 4. Packages first, manifests last.
    $releaseId = Get-GiteeRelease $tag "TermFold $Version" "Mirrored from GitHub release $tag ($channel)." ($channel -eq 'preview')
    Remove-OldPackages
    foreach ($file in $packages) { Send-GiteeFile $releaseId $file }
    foreach ($file in $manifests) { Send-GiteeFile $releaseId $file }
    # Gitee keeps only what the patterns allow: drop installers an earlier mirror uploaded.
    $sink = if ($IsWindows) { 'NUL' } else { '/dev/null' }
    $curl = if ($IsWindows) { 'curl.exe' } else { 'curl' }
    $cfg = Join-Path $work 'curl-token-prune.cfg'
    foreach ($extra in @(@(Invoke-Gitee -Uri "$api/releases/$releaseId/attach_files?per_page=100") | ForEach-Object { $_ } |
            Where-Object { $n = $_.name; -not $patterns.Where({ $n -like $_ }).Count })) {
        Set-Content -Path $cfg -Value "url = `"$api/releases/$releaseId/attach_files/$($extra.id)?access_token=$token`"" -NoNewline
        $code = & $curl -sS -o $sink -w '%{http_code}' -X DELETE -K $cfg 2>&1
        Write-Host "Removed $($extra.name) from Gitee $tag (not mirrored any more): HTTP $(Hide-Token "$code")"
    }
    Remove-Item $cfg -ErrorAction SilentlyContinue

    Remove-OldPackages

    foreach ($c in $advancedManifests.Keys) {
        $channelId = Get-GiteeRelease "channel-$c" "$c update channel" 'Machine-readable update channel mirrored from GitHub.' $true
        Send-GiteeFile $channelId (Get-Item $advancedManifests[$c])
        # What clients actually download must be this version; anything else is a failed mirror.
        $served = (Invoke-RestMethod "https://gitee.com/$GiteeRepository/releases/download/channel-$c/$c.json" -TimeoutSec 60).version
        if ($served -ne $Version) { throw "Gitee channel-$c serves $served, expected $Version." }
        Write-Host "Gitee channel-$c serves $served."
    }
    Write-Host "Mirrored $tag to https://gitee.com/$GiteeRepository/releases/tag/$tag"
} finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
