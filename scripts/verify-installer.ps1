# Run published installers only inside a disposable, offline Windows Sandbox.
param([Parameter(Mandatory)][string]$InputDirectory, [string]$CandidateDirectory, [string]$CandidateSetup, [switch]$SimulateDpi)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path $InputDirectory).Path
$root = Join-Path (Split-Path $source) ('sandbox-' + [guid]::NewGuid().ToString('N'))
$inputFolder = New-Item -ItemType Directory -Path "$root/input" -Force
$outputFolder = New-Item -ItemType Directory -Path "$root/result"
if ($SimulateDpi) {
    if (!$CandidateSetup) { throw 'Provide a candidate built with VERIFY_SETUP_DPI' }
    New-Item -ItemType File -Path "$inputFolder/simulate-dpi" | Out-Null
}
if ($CandidateSetup) {
    Copy-Item -LiteralPath $CandidateSetup -Destination "$inputFolder/candidate.exe"
    (Get-FileHash "$inputFolder/candidate.exe").Hash | Set-Content "$root/candidate.sha256"
}
if ($CandidateDirectory) {
    foreach ($part in 'cli','host') {
        Copy-Item -LiteralPath "$CandidateDirectory/$part" -Destination "$inputFolder/$part" -Recurse
    }
}
foreach ($version in '0.3.1','0.3.2') {
    $name = "TermFold-$version-win-x64-setup.exe"
    $release = gh api "repos/AtomUICommunity/TermFold/releases/tags/v$version" | ConvertFrom-Json
    $asset = $release.assets | Where-Object name -eq $name
    Copy-Item -LiteralPath "$source/$name" -Destination $inputFolder.FullName
    $hash = (Get-FileHash -LiteralPath "$inputFolder/$name").Hash
    if (!$asset -or "sha256:$hash" -ne $asset.digest) { throw "Digest mismatch $name" }
    "$name $hash" | Add-Content "$root/verified.txt"
}
@'
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Windows Sandbox required' }
$app = "$env:LOCALAPPDATA\Programs\TermFold"
$cli = "$app\cli\termfold.exe"
function Install-TermFoldVersion([string]$Version) {
    $setup = Start-Process "C:\Input\TermFold-$Version-win-x64-setup.exe" -ArgumentList '--silent' -PassThru -Wait -WindowStyle Hidden
    "Setup $Version exit $($setup.ExitCode)" | Add-Content C:\Result\checks.txt
    if ($setup.ExitCode) { throw "Installer returned $($setup.ExitCode)" }
    $installed = (Get-Item "$app\TermFold.exe").VersionInfo.ProductVersion
    if (($installed -split '[+]')[0] -ne $Version) { throw "Unexpected installed version $installed" }
    "Installed $installed" | Add-Content C:\Result\checks.txt
    # Both released CLIs require a running host in the installed layout.
    $process = Start-Process "$app\host\TermFold.SessionHost.exe" -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 2
    if ($process.HasExited) { throw 'Installed host exited early' }
    "Host PID $($process.Id)" | Add-Content C:\Result\checks.txt
}
try {
    Set-Location $env:TEMP
    Install-TermFoldVersion '0.3.1'
    $id = & $cli new --name upgrade-proof '--' "$env:SystemRoot\System32\cmd.exe" /d /q 2> C:\Result\old-cli.txt
    if ($LASTEXITCODE -or !$id) { throw 'Could not start old session' }
    $before = & $cli list --json | ConvertFrom-Json
    if ($before.id -ne $id -or $before.state -ne 'running') { throw 'Old session unavailable' }
    if (Test-Path C:\Input\candidate.exe) {
        $silent = Start-Process C:\Input\candidate.exe -ArgumentList '--silent' -Wait -PassThru -WindowStyle Hidden
        if ($silent.ExitCode -ne 1) { throw 'Silent setup did not refuse a live host' }
        'Silent setup refused' | Add-Content C:\Result\checks.txt
        Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System;
using System.Drawing;
using System.Runtime.InteropServices;
public class SetupUi {
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    public static IntPtr FindEdit(IntPtr parent) { return FindWindowEx(parent, IntPtr.Zero, "EDIT", null); }
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr length, System.Text.StringBuilder buffer);
    public static string ReadEdit(IntPtr handle) {
        var buffer = new System.Text.StringBuilder(1024);
        SendMessage(handle, 13, new IntPtr(buffer.Capacity), buffer);
        return buffer.ToString();
    }
    public static string SizeOf(IntPtr handle) {
        Rectangle rect;
        if (!GetWindowRect(handle, out rect)) throw new InvalidOperationException("Window missing");
        return (rect.Width - rect.X) + "x" + (rect.Height - rect.Y);
    }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rectangle bounds);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    public static void Capture(IntPtr hwnd, string file) {
        Rectangle bounds;
        if (!GetWindowRect(hwnd, out bounds)) throw new InvalidOperationException("Missing window");
        using (var image = new Bitmap(bounds.Width - bounds.X, bounds.Height - bounds.Y)) {
            using (var surface = Graphics.FromImage(image)) {
                var dc = surface.GetHdc();
                try {
                    if (!PrintWindow(hwnd, dc, 2)) throw new InvalidOperationException("Window capture failed");
                } finally { surface.ReleaseHdc(dc); }
            }
            image.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }
    }
    [DllImport("user32.dll")] public static extern IntPtr GetLastActivePopup(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr hwnd, int id);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr hwnd, int msg, int w, int l);
}
"@
        $ui = Start-Process C:\Input\candidate.exe -PassThru
        if (!$ui.WaitForInputIdle(10000)) { throw 'Setup window missing' }
        Start-Sleep -Seconds 1
        $ui.Refresh()
        $window = $ui.MainWindowHandle
        $scale = [SetupUi]::GetDpiForWindow($window) / 96.0
        function Show-BusyDialog {
            $point = ([int](330*$scale) -shl 16) + [int](460*$scale)
            [void][SetupUi]::PostMessageW($window,0x202,0,$point)
            for ($i=0; $i -lt 50; $i++) {
                Start-Sleep -Milliseconds 100
                $popup = [SetupUi]::GetLastActivePopup($window)
                if ($popup -ne $window -and [SetupUi]::GetDlgItem($popup,4) -ne [IntPtr]::Zero -and [SetupUi]::GetDlgItem($popup,2) -ne [IntPtr]::Zero) { return $popup }
            }
            throw 'Retry/Cancel prompt missing'
        }
        "Install scale $scale" | Add-Content C:\Result\checks.txt
        if (Test-Path C:\Input\simulate-dpi) {
            $edit = [SetupUi]::FindEdit($window)
            if (!$edit.ToInt64()) { throw 'Missing directory edit control' }
            if ([SetupUi]::ReadEdit($edit) -ne $app) { throw 'Unexpected default directory' }
            foreach ($dpi in 120,144,96) {
                [void][SetupUi]::PostMessageW($window,0x8004,$dpi,0)
                Start-Sleep -Milliseconds 500
                $size = [SetupUi]::SizeOf($window)
                $field = [SetupUi]::SizeOf($edit)
                "Simulated $dpi window $size edit $field" | Add-Content C:\Result\checks.txt
                # Exercise a complete language cycle at this scale, restoring the initial language.
                $languagePoint = ([int](25*$dpi/96) -shl 16) + [int](435*$dpi/96)
                $captures = foreach ($index in 1..3) {
                    $imagePath = "C:\Result\layout-$dpi-$index.png"
                    [SetupUi]::Capture($window,$imagePath)
                    (Get-FileHash -LiteralPath $imagePath).Hash
                    if ([SetupUi]::ReadEdit($edit) -ne $app) { throw 'Language switch changed the directory' }
                    if (![SetupUi]::PostMessageW($window,0x202,0,$languagePoint)) { throw 'Language click failed' }
                    Start-Sleep -Milliseconds 400
                }
                if (($captures | Sort-Object -Unique).Count -ne 3) { throw "Missing language layout at $dpi DPI" }
                "Three distinct layouts at $dpi DPI" | Add-Content C:\Result\checks.txt
                if ($size -ne @{120='675x475';144='810x570';96='540x380'}[$dpi] -or
                    $field -ne @{120='478x25';144='573x30';96='382x20'}[$dpi] -or
                    [SetupUi]::ReadEdit($edit) -ne $app) { throw 'DPI layout or path mismatch' }
            }
        }
        foreach ($index in 1..3) {
            $dialog = Show-BusyDialog
            Start-Sleep -Milliseconds 300
            [SetupUi]::Capture($dialog,"C:\Result\busy-$index.png")
            [void][SetupUi]::PostMessageW($dialog,0x111,2,0)
            Start-Sleep -Milliseconds 500
            $languagePoint = ([int](25*$scale) -shl 16) + [int](435*$scale)
            [void][SetupUi]::PostMessageW($window,0x202,0,$languagePoint)
        }
        $live = & $cli list --json | ConvertFrom-Json
        if ($live.id -ne $id -or $live.state -ne 'running' -or !$live.pid -or $live.pid -ne $before.pid) { throw 'Cancel lost original session' }
        if ((Get-Item "$app\TermFold.exe").VersionInfo.ProductVersion -notlike '0.3.1*') { throw 'Setup changed files before retry' }
        'Cancel retained live session and 0.3.1' | Add-Content C:\Result\checks.txt
        $dialog = Show-BusyDialog
    }
    $stop = Start-Process "$app\TermFold.exe" -ArgumentList '--shutdown-host' -PassThru -Wait -WindowStyle Hidden
    if ($stop.ExitCode) { throw 'Old host shutdown failed' }
    if (Test-Path C:\Input\candidate.exe) {
        [void][SetupUi]::PostMessageW($dialog,0x111,4,0)
        for ($i=0; $i -lt 100; $i++) {
            Start-Sleep -Milliseconds 300
            if ((Get-Item "$app\TermFold.exe" -ErrorAction SilentlyContinue).VersionInfo.ProductVersion -like '0.3.2*' -and
                (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TermFold').DisplayVersion -eq '0.3.2') { break }
        }
        if ($i -eq 100) { throw 'Retry failed to install 0.3.2' }
        'Retry installed 0.3.2' | Add-Content C:\Result\checks.txt
        Start-Process "$app\host\TermFold.SessionHost.exe" -WindowStyle Hidden
        Start-Sleep -Seconds 2
    } else {
        Install-TermFoldVersion '0.3.2'
    }
    $next = & $cli new --name after-upgrade '--' "$env:SystemRoot\System32\cmd.exe" /d /q 2> C:\Result\new-cli.txt
    if ($LASTEXITCODE -or !$next) { throw 'New session unavailable' }
    $sessions = & $cli list --json | ConvertFrom-Json
    $sessions | Select-Object id,name,state,restoredFromState | ConvertTo-Json | Set-Content C:\Result\sessions.json
    $history = $sessions | Where-Object id -eq $id
    if (!$history.restoredFromState -or $history.name -ne 'upgrade-proof' -or $history.state -ne 'exited') { throw 'Old history missing' }
    if (!($sessions | Where-Object { $_.id -eq $next -and $_.state -eq 'running' })) { throw 'New process missing' }
    & $cli list --compact | Set-Content C:\Result\compact.txt -Encoding UTF8
    if ($LASTEXITCODE) { throw 'Compact listing failed' }
    if (Test-Path C:\Input\candidate.exe) {
        $reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TermFold'
        $active = $sessions | Where-Object id -eq $next
        $silent = Start-Process "$app\uninstall.exe" -ArgumentList '--silent' -Wait -PassThru -WindowStyle Hidden
        if ($silent.ExitCode -ne 1) { throw 'Silent uninstall did not refuse a live host' }
        'Silent uninstall refused' | Add-Content C:\Result\checks.txt
        $remove = Start-Process "$app\uninstall.exe" -PassThru
        if (!$remove.WaitForInputIdle(10000)) { throw 'Uninstall window missing' }
        Start-Sleep -Seconds 1
        $remove.Refresh()
        $window = $remove.MainWindowHandle
        $scale = [SetupUi]::GetDpiForWindow($window) / 96.0
        $dialog = Show-BusyDialog
        [void][SetupUi]::PostMessageW($dialog,0x111,2,0)
        Start-Sleep -Milliseconds 500
        $live = & $cli list --json | ConvertFrom-Json | ForEach-Object { $_ } | Where-Object id -eq $next
        if (!$live.pid -or $live.pid -ne $active.pid -or $live.state -ne 'running' -or
            (Get-ItemProperty $reg).DisplayVersion -ne '0.3.2') { throw 'Uninstall cancel lost session or registration' }
        'Uninstall cancel retained live session and registration' | Add-Content C:\Result\checks.txt
        $dialog = Show-BusyDialog
        $stop = Start-Process "$app\TermFold.exe" -ArgumentList '--shutdown-host' -PassThru -Wait -WindowStyle Hidden
        if ($stop.ExitCode) { throw 'New host shutdown failed' }
        [void][SetupUi]::PostMessageW($dialog,0x111,4,0)
        for ($i=0; $i -lt 100; $i++) {
            Start-Sleep -Milliseconds 300
            if (!(Test-Path $reg) -and !(Test-Path "$app\TermFold.exe") -and
                !(Test-Path $cli) -and !(Test-Path "$app\host\TermFold.SessionHost.exe")) { break }
        }
        if ($i -eq 100) { throw 'Uninstall retry failed to remove binaries and registration' }
        'Uninstall retry removed binaries and registration' | Add-Content C:\Result\checks.txt
        Start-Sleep -Seconds 4
        [void][SetupUi]::PostMessageW($window,0x10,0,0)
        if (!$remove.WaitForExit(10000)) { throw 'Uninstaller did not close' }
        for ($i = 0; $i -lt 50 -and (Test-Path "$app\uninstall.exe"); $i++) {
            Start-Sleep -Milliseconds 200
        }
        if (Test-Path "$app\uninstall.exe") { throw 'Uninstaller left its executable behind' }
        'Uninstaller removed itself' | Add-Content C:\Result\checks.txt
    }
    if (Test-Path C:\Input\cli) {
        $env:TERMFOLD_PIPE = 'cold-' + [guid]::NewGuid().ToString('N')
        $candidate = 'C:\Input\cli\termfold.exe'
        $watch = Start-Job {
            Start-Sleep -Seconds 15
            Get-Process -Name termfold,TermFold.SessionHost,cmd -ErrorAction SilentlyContinue |
                Select-Object Id,Path,MainWindowTitle | Out-File C:\Result\processes.txt
        }
        & $candidate --help | Out-File C:\Result\help.txt
        $cold = & $candidate new --name cold-proof '--' "$env:SystemRoot\System32\cmd.exe" /d /q
        if ($LASTEXITCODE -or !$cold) { throw 'Candidate cold start failed' }
        $created = & $candidate list --json | ConvertFrom-Json
        if (@($created).Count -ne 1 -or $created.id -ne $cold -or $created.state -ne 'running') { throw 'Cold session missing' }
        "Cold start $cold running" | Add-Content C:\Result\checks.txt
    }
    'PASS' | Set-Content C:\Result\status.txt
} catch {
    $_ | Out-String | Set-Content C:\Result\error.txt
    'FAIL' | Set-Content C:\Result\status.txt
}
'@ | Set-Content "$inputFolder/check.ps1" -Encoding ASCII
$read = [Security.SecurityElement]::Escape($inputFolder.FullName)
$write = [Security.SecurityElement]::Escape($outputFolder.FullName)
@"
<Configuration>
  <Networking>Disable</Networking>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <MappedFolders>
    <MappedFolder><HostFolder>$read</HostFolder><SandboxFolder>C:\Input</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$write</HostFolder><SandboxFolder>C:\Result</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Input\check.ps1</Command></LogonCommand>
</Configuration>
"@ | Set-Content "$root/test.wsb" -Encoding utf8
Write-Host "Evidence $root"
$sandbox = Start-Process WindowsSandbox.exe -ArgumentList "`"$root/test.wsb`"" -PassThru -WindowStyle Hidden
$timeout = [DateTime]::UtcNow.AddMinutes(5)
try {
    while (!(Test-Path "$outputFolder/status.txt")) {
        if ($sandbox.HasExited -or [DateTime]::UtcNow -gt $timeout) { throw 'No result from Windows Sandbox' }
        Start-Sleep -Seconds 3
    }
} finally {
    if (!$sandbox.HasExited) {
        $sandbox.Kill($true)
        $sandbox.WaitForExit(10000) | Out-Null
    }
}
if ((Get-Content "$outputFolder/status.txt") -ne 'PASS') { throw (Get-Content "$outputFolder/error.txt" -Raw) }
Get-Content "$outputFolder/checks.txt"
Get-Content "$outputFolder/sessions.json"
