# Records fixed scenarios (two silent panes, the same marked as working, heavy output, ten terminals that print a line
# a second) and compares
# them with docs/performance-baseline.json. Run it on the same computer before a release: a value more than 20% worse
# than the record is reported, and -Update makes the new values the record. Uses its own data folder and host.
# -Trace <dotnet-trace> also records where the idle time goes. -Exe measures an existing verification build.
param([switch]$Aot, [switch]$Update, [string]$Trace = '', [string]$Exe = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src/TermFold.Desktop/TermFold.Desktop.csproj'
if (-not $Exe) {
    if ($Aot) {
        # The native linker setup looks for vswhere; outside a Developer prompt it is not on PATH.
        $vs = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
        if (Test-Path (Join-Path $vs 'vswhere.exe')) { $env:PATH = "$vs;$env:PATH" }
        $bin = Join-Path $root 'artifacts/measure-aot'
        & dotnet publish $project -c Release -r win-x64 --self-contained true -o $bin -v minimal -p:VerifyUi=true `
            -p:PublishAot=true -p:PublishReadyToRun=false -p:PublishSingleFile=false -p:OptimizationPreference=Size
    } else {
        & dotnet build $project -c Release -v minimal -p:VerifyUi=true
        $bin = Join-Path $root 'src/TermFold.Desktop/bin/Release/net10.0'
    }
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    $Exe = Join-Path $bin 'TermFold.exe'
}
$mode = if ($Aot) { 'aot' } else { 'jit' }
$evidence = Join-Path $root ('artifacts/baseline-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + "-$mode")
New-Item -ItemType Directory -Force $evidence | Out-Null
$names = 'TERMFOLD_DATA', 'GROUPWORKBENCH_DATA', 'TERMFOLD_MEASURE', 'TERMFOLD_SESSION_ID', 'TERMFOLD_PIPE'
$saved = @{}; foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    $env:TERMFOLD_DATA = $evidence; $env:GROUPWORKBENCH_DATA = $evidence; $env:TERMFOLD_MEASURE = 'baseline'
    $env:TERMFOLD_SESSION_ID = $null; $env:TERMFOLD_PIPE = $null
    $process = Start-Process -FilePath $Exe -ArgumentList '--verify-ui' -WorkingDirectory $root -PassThru
    $verification = Join-Path $evidence 'verification'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $traced = -not $Trace
    while (-not $process.HasExited) {
        if ($clock.Elapsed.TotalMinutes -gt 4) { $process.Kill($true); throw 'Measurement timed out.' }
        if (-not $traced -and (Test-Path "$verification/idle.started")) {
            $traced = $true
            & $Trace collect -p $process.Id --duration 00:00:12 --profile dotnet-sampled-thread-time -o "$evidence/idle.nettrace" --format Speedscope | Out-Null
        }
        Start-Sleep -Milliseconds 300
    }
} finally { foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) } }
if (-not (Test-Path "$verification/baseline.json")) {
    throw "No measurement was written: $(Get-Content "$verification/measure.tsv" -Raw -ErrorAction SilentlyContinue)"
}
$now = Get-Content "$verification/baseline.json" -Raw | ConvertFrom-Json
$recordPath = Join-Path $root 'docs/performance-baseline.json'
$record = if (Test-Path $recordPath) { Get-Content $recordPath -Raw | ConvertFrom-Json -AsHashtable } else { @{} }
$worse = @()
foreach ($value in $now.PSObject.Properties) {
    $old = if ($record[$mode]) { $record[$mode][$value.Name] } else { $null }
    "{0,-24} {1,8} (record: {2})" -f $value.Name, $value.Value, ($old ?? 'none')
    # Small values jump by more than 20% through noise alone.
    $noise = if ($value.Name -like '*Percent') { 0.5 } else { 0.2 }
    if ($null -ne $old -and $value.Value -gt $old * 1.2 -and $value.Value - $old -gt $noise) { $worse += "$($value.Name): $old -> $($value.Value)" }
}
if ($worse) { Write-Warning ("More than 20% worse than the record:`n" + ($worse -join "`n")) }
if ($Update) {
    $record[$mode] = [ordered]@{}
    foreach ($value in $now.PSObject.Properties) { $record[$mode][$value.Name] = $value.Value }
    $record[$mode]['measured'] = Get-Date -Format 'yyyy-MM-dd'
    $record | ConvertTo-Json -Depth 5 | Set-Content $recordPath
}
"Evidence: $evidence"
