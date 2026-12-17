# Times TermFold's start-up from the desktop log's "Boot:" lines against the process start time.
# Cold: a fresh data folder, so the background host starts too (first launch after sign-in).
# Warm: the host and a terminal from an earlier launch are still running (reopening the window).
# Each run uses its own data folder under artifacts/, so an installed TermFold is untouched; only
# processes this script started are stopped. -Exe times an existing build instead of publishing one.
# runtimeMs is process creation to Program's first line. It is not TermFold's code: on a machine whose
# security software inspects .NET processes it was about 1 s even for an empty Native AOT program (and
# for dotnet.exe), against tens of milliseconds elsewhere. Compare windowShownMs - runtimeMs and
# readyMs - runtimeMs across builds.
param([int]$Runs = 5, [string]$Exe = '', [string]$Label = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Exe) {
    $vs = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    if (Test-Path (Join-Path $vs 'vswhere.exe')) { $env:PATH = "$vs;$env:PATH" }
    $bin = Join-Path $root 'artifacts/startup-aot'
    # The flags the release packaging uses for the Native AOT build.
    & dotnet publish (Join-Path $root 'src/TermFold.Desktop/TermFold.Desktop.csproj') -c Release -r win-x64 --self-contained true `
        -o $bin -v minimal -p:PublishAot=true -p:PublishReadyToRun=false -p:PublishSingleFile=false -p:OptimizationPreference=Size
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    $Exe = Join-Path $bin 'TermFold.exe'
}
$evidence = Join-Path $root ('artifacts/startup-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + $(if ($Label) { "-$Label" } else { '' }))
New-Item -ItemType Directory -Force $evidence | Out-Null
$saved = @{ TERMFOLD_DATA = $env:TERMFOLD_DATA; GROUPWORKBENCH_DATA = $env:GROUPWORKBENCH_DATA }

function Use-Data([string]$dir) { $env:TERMFOLD_DATA = $dir; $env:GROUPWORKBENCH_DATA = $dir }

# Starts the desktop on $dir, waits for "Boot: ready" in its log and returns the phase times in ms.
function Measure-Launch([string]$dir) {
    Use-Data $dir
    $before = @(Get-ChildItem (Join-Path $dir 'logs') -Filter 'desktop-*.log' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
    $offsets = @{}; foreach ($f in $before) { $offsets[$f] = (Get-Item $f).Length }
    $process = Start-Process -FilePath $Exe -WorkingDirectory $dir -PassThru
    $started = $process.StartTime
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $shown = $null; $ready = $null
    while (-not $ready) {
        if ($clock.Elapsed.TotalSeconds -gt 60) { $process.Kill(); throw "No 'Boot: ready' within 60 s ($dir)." }
        if ($process.HasExited) { throw "TermFold exited during start-up ($dir), exit code $($process.ExitCode)." }
        Start-Sleep -Milliseconds 100
        foreach ($log in @(Get-ChildItem (Join-Path $dir 'logs') -Filter 'desktop-*.log' -ErrorAction SilentlyContinue)) {
            $stream = [IO.File]::Open($log.FullName, 'Open', 'Read', 'ReadWrite')
            try {
                $null = $stream.Seek([long]($offsets[$log.FullName] ?? 0), 'Begin')
                $text = (New-Object IO.StreamReader($stream)).ReadToEnd()
            } finally { $stream.Dispose() }
            foreach ($line in $text -split "`n") {
                if ($line -notmatch '^(\S+ \S+ \S+) \[\w+\] Boot: (window shown|ready)\b.*? at (\d+)ms') { continue }
                $at = [DateTimeOffset]::ParseExact($Matches[1], 'yyyy-MM-dd HH:mm:ss.fff zzz', [Globalization.CultureInfo]::InvariantCulture)
                $entry = [pscustomobject]@{ Total = ($at.LocalDateTime - $started).TotalMilliseconds; Boot = [int]$Matches[3] }
                if ($Matches[2] -eq 'window shown') { $shown = $entry } else { $ready = $entry }
            }
        }
    }
    Start-Sleep -Milliseconds 500
    $process.Kill(); $process.WaitForExit()
    [pscustomobject]@{
        # Process creation to Program's static start: the runtime and the executable loading.
        runtimeMs = [int]($shown.Total - $shown.Boot)
        windowShownMs = [int]$shown.Total
        readyMs = [int]$ready.Total
    }
}

function Stop-Host([string]$dir) {
    Use-Data $dir
    & $Exe --shutdown-host | Out-Null
    Start-Sleep -Milliseconds 500
}

$rows = @()
try {
    for ($i = 1; $i -le $Runs; $i++) {
        $dir = Join-Path $evidence "cold-$i"
        New-Item -ItemType Directory -Force $dir | Out-Null
        try { $rows += (Measure-Launch $dir) | Select-Object @{ n = 'kind'; e = { 'cold' } }, * } finally { Stop-Host $dir }
    }
    $warm = Join-Path $evidence 'warm'
    New-Item -ItemType Directory -Force $warm | Out-Null
    try {
        # The priming launch starts the host and leaves its terminal running for the timed ones.
        $null = Measure-Launch $warm
        for ($i = 1; $i -le $Runs; $i++) { $rows += (Measure-Launch $warm) | Select-Object @{ n = 'kind'; e = { 'warm' } }, * }
    } finally { Stop-Host $warm }
} finally { foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) } }

$rows | Select-Object kind, runtimeMs, windowShownMs, readyMs | Format-Table -AutoSize | Out-String | Write-Host
foreach ($kind in 'cold', 'warm') {
    $set = $rows | Where-Object kind -eq $kind
    $median = { param($values) $sorted = @($values | Sort-Object); $sorted[[int][Math]::Floor($sorted.Count / 2)] }
    Write-Host ("{0}: median runtime {1} ms, window shown {2} ms, ready {3} ms" -f $kind,
        (& $median $set.runtimeMs), (& $median $set.windowShownMs), (& $median $set.readyMs))
}
$rows | Export-Csv (Join-Path $evidence 'startup.csv') -NoTypeInformation
Write-Host "Evidence: $evidence"
