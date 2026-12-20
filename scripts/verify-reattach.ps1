param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
& dotnet build (Join-Path $root 'src/TermFold.Desktop/TermFold.Desktop.csproj') -c $Configuration -p:VerifyUi=true -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
$exe = Join-Path $root "src/TermFold.Desktop/bin/$Configuration/net10.0/TermFold.exe"
$previousData = $env:TERMFOLD_DATA
$evidence = Join-Path $root ('artifacts/reattach-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $evidence | Out-Null
Write-Host "Evidence: $evidence"
try {
    $env:TERMFOLD_DATA = $evidence
    foreach ($expected in 'before.txt','passed.txt') {
        $desktop = Start-Process -FilePath $exe -ArgumentList '--verify-ui','--verify-reattach' -WorkingDirectory $root -PassThru -WindowStyle Hidden
        if (!$desktop.WaitForExit(40000)) {
            $desktop.Kill()
            throw "Desktop timed out before $expected"
        }
        if (Test-Path (Join-Path $evidence 'failure.txt')) { throw (Get-Content (Join-Path $evidence 'failure.txt') -Raw) }
        if ($desktop.ExitCode -ne 0 -or !(Test-Path (Join-Path $evidence $expected))) { throw "Missing $expected" }
        Get-Content (Join-Path $evidence $expected)
    }
} finally {
    $env:TERMFOLD_DATA = $previousData
    $statePath = Join-Path $evidence 'verification-host-state.json'
    Get-CimInstance Win32_Process -Filter "Name='TermFold.SessionHost.exe'" |
        Where-Object { $_.CommandLine -and $_.CommandLine.Contains($statePath) } |
        ForEach-Object { [System.Diagnostics.Process]::GetProcessById($_.ProcessId).Kill($true) }
}
