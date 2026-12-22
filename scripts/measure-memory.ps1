# Measures TermFold's memory and idle CPU through a fixed scenario (see MainWindow.Measure.cs): terminals,
# splits, heavy output, hidden workspaces, open/close cycles. Runs in its own data folder, so an installed
# TermFold and its sessions are untouched. -Aot measures the Native AOT build users run; without it, the
# JIT build (Release), whose managed heap is the one to inspect with dotnet-gcdump.
# -Switching instead times switching workspaces with long output, for 0 to 3 kept workspaces.
# -HeapDumps (JIT only) takes a dotnet-gcdump at the scenario's dump points, for dotnet-gcdump report.
param([switch]$Aot, [string]$Configuration = 'Release', [string]$Label = '', [switch]$HeapDumps, [switch]$Switching)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src/TermFold.Desktop/TermFold.Desktop.csproj'
if ($Aot) {
    # The native linker setup looks for vswhere; outside a Developer prompt it is not on PATH.
    $vs = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    if (Test-Path (Join-Path $vs 'vswhere.exe')) { $env:PATH = "$vs;$env:PATH" }
    $bin = Join-Path $root 'artifacts/measure-aot'
    & dotnet publish $project -c Release -r win-x64 --self-contained true -o $bin -v minimal -p:VerifyUi=true `
        -p:PublishAot=true -p:PublishReadyToRun=false -p:PublishSingleFile=false -p:OptimizationPreference=Size
}
else {
    & dotnet build $project -c $Configuration -v minimal -p:VerifyUi=true
    $bin = Join-Path $root "src/TermFold.Desktop/bin/$Configuration/net10.0"
}
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$name = 'measure-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + $(if ($Aot) { '-aot' } else { '-jit' }) + $(if ($Label) { "-$Label" } else { '' })
$evidence = Join-Path $root "artifacts/$name"
New-Item -ItemType Directory -Force $evidence | Out-Null
$saved = @{ TERMFOLD_DATA = $env:TERMFOLD_DATA; GROUPWORKBENCH_DATA = $env:GROUPWORKBENCH_DATA; TERMFOLD_MEASURE = $env:TERMFOLD_MEASURE; TERMFOLD_MEASURE_DUMP = $env:TERMFOLD_MEASURE_DUMP }
try {
    $env:TERMFOLD_DATA = $evidence; $env:GROUPWORKBENCH_DATA = $evidence; $env:TERMFOLD_MEASURE = if ($Switching) { 'switch' } else { '1' }
    $env:TERMFOLD_MEASURE_DUMP = if ($HeapDumps -and -not $Aot) { '1' } else { $null }
    $process = Start-Process -FilePath (Join-Path $bin 'TermFold.exe') -ArgumentList '--verify-ui' -WorkingDirectory $root -PassThru
    $verification = Join-Path $evidence 'verification'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not $process.HasExited) {
        if ($clock.Elapsed.TotalMinutes -gt 10) { $process.Kill(); throw 'Measurement timed out after 10 minutes.' }
        foreach ($request in @(Get-ChildItem $verification -Filter 'dump-*.request' -ErrorAction SilentlyContinue)) {
            $dumpName = $request.BaseName
            & dotnet-gcdump collect -p (Get-Content $request.FullName) -o (Join-Path $evidence "$dumpName.gcdump") | Out-Null
            Remove-Item $request.FullName
            Set-Content (Join-Path $verification "$dumpName.done") '1'
            Write-Host "Heap snapshot: $dumpName"
        }
        Start-Sleep -Milliseconds 500
    }
} finally { foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) } }

$result = Join-Path $evidence 'verification/measure.tsv'
if (-not (Test-Path $result)) { throw "No measurement was written ($result)." }
$rows = Import-Csv $result -Delimiter "`t"
$rows | Where-Object step -ne 'ERROR' | Format-Table step, panes, terminals, sessions, workingSetMB, privateMB, managedLiveMB, gcCommittedMB, floodSeconds -AutoSize | Out-String -Width 220 | Write-Host
$failed = $rows | Where-Object step -eq 'ERROR'
if ($failed) { throw "Measurement failed: $($failed.terminals)" }
Write-Host "Evidence: $result"
