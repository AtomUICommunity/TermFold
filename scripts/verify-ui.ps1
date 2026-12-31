# -RealInput also runs the checks that drive the real mouse and keyboard: leave the machine alone meanwhile.
param([string]$Configuration = 'Debug', [switch]$RealInput)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
& dotnet build (Join-Path $root 'src/TermFold.Desktop/TermFold.Desktop.csproj') -c $Configuration -p:VerifyUi=true -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
$evidence = Join-Path $root ('artifacts/ui-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force $evidence | Out-Null
$previousData = $env:GROUPWORKBENCH_DATA
$previousTermFoldData = $env:TERMFOLD_DATA
$previousRealInput = $env:TERMFOLD_VERIFY_REAL_INPUT
try {
    $env:TERMFOLD_DATA = $evidence
    $env:GROUPWORKBENCH_DATA = $evidence
    $env:TERMFOLD_VERIFY_REAL_INPUT = if ($RealInput) { '1' } else { $null }
    $exe = Join-Path $root "src/TermFold.Desktop/bin/$Configuration/net10.0/TermFold.exe"
    $process = Start-Process -FilePath $exe -ArgumentList '--verify-ui' -WorkingDirectory $root -PassThru
    $resultPath = Join-Path $evidence 'verification/ui-result.json'
    $cycles = 0
    if ([int]::TryParse($env:TERMFOLD_VERIFY_WINDOW_CYCLES, [ref]$cycles)) {
        $cycles = [Math]::Clamp($cycles, 1, 5000)
    }
    $sshTimeout = if ($env:TERMFOLD_VERIFY_SSH_PORT) { 90000 } else { 0 }
    if (-not $process.WaitForExit(110000 + $sshTimeout + 5000 * $cycles)) {
        # This isolated verification process owns its dedicated host and test shells.
        $process.Kill($true)
        # A failed run writes its result and can then stay open: report that failure, not a bare timeout.
        if (Test-Path $resultPath) {
            $timedOut = Get-Content -Raw $resultPath | ConvertFrom-Json
            if (-not $timedOut.Passed) { Write-Host $timedOut.Error; throw 'UI verification failed (the app did not exit afterwards).' }
        }
        throw 'UI verification timed out. Inspect logs in the evidence folder.'
    }
    if (-not (Test-Path $resultPath)) {
        # The app can die before it opens its log: a Cli ProjectReference once copied termfold.deps.json next
        # to TermFold.exe and, on a case-insensitive filesystem, replaced the desktop app's own manifest.
        # Report the exit code and whatever did get logged instead of a bare "no result".
        Write-Host "UI verification produced no result (exit code $($process.ExitCode))."
        foreach ($log in Get-ChildItem (Join-Path $evidence 'logs') -Filter *.log -ErrorAction SilentlyContinue) {
            Write-Host "--- $($log.Name) (last 40 lines) ---"
            Get-Content $log.FullName -Tail 40
        }
        throw "No verification result (app exited with $($process.ExitCode)). Inspect $evidence."
    }
    $result = Get-Content -Raw $resultPath | ConvertFrom-Json
    $result | ConvertTo-Json -Depth 10
    if (-not $result.Passed) {
        if ($env:GITHUB_ACTIONS -eq 'true' -and $result.Error) {
            $firstLine = ($result.Error -split "`r?`n")[0]
            Write-Host "::error title=UI verification failed::$firstLine"
        }
        throw 'UI verification failed.'
    }
    Write-Host "Evidence: $evidence"
} finally { $env:GROUPWORKBENCH_DATA = $previousData; $env:TERMFOLD_DATA = $previousTermFoldData; $env:TERMFOLD_VERIFY_REAL_INPUT = $previousRealInput }
