param(
  [ValidateSet('win-x64','win-arm64','linux-x64','linux-arm64','osx-x64','osx-arm64')][string]$Runtime,
  [string]$Version = '',
  [switch]$Aot,
  [switch]$SkipPublish
)
$ErrorActionPreference = 'Stop'
if (-not $Version) { $Version = (& "$PSScriptRoot/get-version.ps1").Version }
if ($Version -notmatch '^\d+\.\d+\.\d+(-preview\.\d+)?$') { throw 'Invalid package version.' }
$root = Split-Path $PSScriptRoot -Parent
if (-not $SkipPublish) { & "$PSScriptRoot/publish.ps1" -Runtime $Runtime -SelfContained -Aot:$Aot -Version $Version }
$mode = if ($Aot) { 'aot' } else { 'self-contained' }
$publish = Join-Path $root "artifacts/TermFold-$Runtime-$mode"
if ($Aot -and $SkipPublish) { & "$PSScriptRoot/assert-native-publish.ps1" -Runtime $Runtime }
$exe = if ($Runtime.StartsWith('win-')) { 'TermFold.exe' } else { 'TermFold' }
$hostExe = if ($Runtime.StartsWith('win-')) { 'TermFold.SessionHost.exe' } else { 'TermFold.SessionHost' }
$cliExe = if ($Runtime.StartsWith('win-')) { 'termfold.exe' } else { 'termfold' }
foreach ($required in @($exe, "host/$hostExe", "cli/$cliExe", 'THIRD-PARTY-NOTICES.md', 'LICENSE', 'COPYING', 'licenses/AtomUI-LICENSE.txt')) {
  if (-not (Test-Path (Join-Path $publish $required))) { throw "Missing publish artifact: $required" }
}
$dist = Join-Path $root "artifacts/releases/$Version/packages"
New-Item -ItemType Directory -Force $dist | Out-Null
$icon = Join-Path $root 'src/TermFold.Desktop/Assets/app.png'
$numericVersion = $Version.Split('-')[0]
if ($Runtime.StartsWith('win-')) {
  if (-not ($IsWindows -or $env:OS -eq 'Windows_NT')) { throw 'Build Windows installers on Windows.' }
  # Custom Win32 Native AOT single-file installer: compress published tree into a solid tar.br
  # stream, publish TermFold.Setup.exe (Native AOT), and append payload + trailer ("TFSETUP2").
  $setupOut = Join-Path $root "artifacts/TermFold.Setup-$Runtime"
  $setupProj = Join-Path $root 'src/TermFold.Setup/TermFold.Setup.csproj'
  $setupArgs = @('publish', $setupProj, '-c', 'Release', '-r', $Runtime, '--self-contained', 'true', '-o', $setupOut, '-v', 'minimal', "-p:Version=$numericVersion", '-p:PublishAot=true', '-p:OptimizationPreference=Size', '-p:CopyOutputSymbolsToPublishDirectory=false')
  & dotnet @setupArgs
  if ($LASTEXITCODE -ne 0) { throw "TermFold.Setup publish failed for $Runtime." }

  $stubExe = Join-Path $setupOut 'TermFold.Setup.exe'
  if (-not (Test-Path $stubExe)) { throw "Missing setup stub: $stubExe" }
  # Ship the current, manifest-aware uninstaller with in-app updates too.
  $zipPath = Join-Path $dist "TermFold-$Version-$Runtime.zip"
  if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
  Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zipPath -CompressionLevel Optimal
  $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Update)
  try { [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $stubExe, 'uninstall.exe') | Out-Null }
  finally { $zip.Dispose() }

  $tarBrPath = Join-Path $setupOut 'payload.tar.br'
  if (Test-Path $tarBrPath) { Remove-Item $tarBrPath -Force }

  # PowerShell 5.1 runs on .NET Framework 4.8 (no System.Formats.Tar / BrotliStream), so use a tiny
  # inline .NET 10 helper or dotnet fsi? Even simpler: call a small dotnet build/run or .NET 10 script!
  # Actually we can use TarFile + BrotliStream via `dotnet fsi`? No, let's check if TermFold.Setup or dotnet can create tar.br, OR add `--pack` mode to TermFold.Setup? Wait: TermFold.Setup is Native AOT! It ALREADY has System.Formats.Tar and BrotliStream!
  # WAIT A SECOND — `TermFold.Setup.exe --pack <publishDir> <outTarBr>`!!
  $packProc = Start-Process -FilePath $stubExe -ArgumentList '--pack', $publish, $tarBrPath -Wait -PassThru -NoNewWindow
  if ($packProc.ExitCode -ne 0 -or -not (Test-Path $tarBrPath)) { throw 'Solid tar.br payload creation failed.' }

  $setupExe = Join-Path $dist "TermFold-$Version-$Runtime-setup.exe"
  if (Test-Path $setupExe) { Remove-Item $setupExe -Force }

  $stubBytes = [System.IO.File]::ReadAllBytes($stubExe)
  $payloadBytes = [System.IO.File]::ReadAllBytes($tarBrPath)
  $verBytes = [System.Text.Encoding]::UTF8.GetBytes($Version)
  $magicBytes = [System.Text.Encoding]::ASCII.GetBytes('TFSETUP2')

  $fs = [System.IO.File]::Open($setupExe, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
  try {
    $fs.Write($stubBytes, 0, $stubBytes.Length)
    $fs.Write($payloadBytes, 0, $payloadBytes.Length)
    $fs.Write($verBytes, 0, $verBytes.Length)
    $bw = New-Object System.IO.BinaryWriter($fs)
    $bw.Write([Int64]$stubBytes.Length)
    $bw.Write([Int64]$payloadBytes.Length)
    $bw.Write([Int32]$verBytes.Length)
    $bw.Write($magicBytes)
    $bw.Flush()
  } finally {
    $fs.Dispose()
  }
  & $setupExe --verify-payload
  if ($LASTEXITCODE -ne 0) { throw "Setup payload verification failed for $setupExe." }
} elseif ($Runtime.StartsWith('linux-')) {
  if (-not $IsLinux) { throw 'Build Linux packages on Linux.' }
  $arch = if ($Runtime.EndsWith('arm64')) { 'arm64' } else { 'amd64' }
  $rpmArch = if ($Runtime.EndsWith('arm64')) { 'aarch64' } else { 'x86_64' }
  # Debian sorts "~" before the empty string, so a preview installs below its release; rpm and
  # pacman use the same idea with a leading "0." release (pacman requires a <pkgver>-<pkgrel> pair).
  $debVersion = $Version.Replace('-preview.', '~preview.')
  $rpmRelease = if ($Version.Contains('-')) { '0.' + $Version.Split('-', 2)[1] } else { '1' }
  $pkgVersion = "$numericVersion-$rpmRelease"
  # Stage on the Linux filesystem; Windows-mounted workspaces may expose fixed 0777 modes.
  $stage = Join-Path ([IO.Path]::GetTempPath()) ("termfold-linux-" + [guid]::NewGuid().ToString('N'))
  $app = Join-Path $stage 'opt/termfold'
  New-Item -ItemType Directory -Force $app, "$stage/DEBIAN", "$stage/usr/share/applications", "$stage/usr/bin", "$stage/usr/share/icons/hicolor/512x512/apps", "$stage/usr/share/pixmaps" | Out-Null
  Copy-Item "$publish/*" $app -Recurse
  @"
Package: termfold
Version: $debVersion
Section: utils
Priority: optional
Architecture: $arch
Maintainer: TermFold <noreply@github.com>
Depends: libc6, libgcc-s1, libstdc++6, zlib1g, libssl3t64 | libssl3, libicu78 | libicu76 | libicu74 | libicu72 | libicu70, libx11-6, libice6, libsm6, libfontconfig1, libfreetype6
Description: TermFold terminal workspace
"@ | Set-Content "$stage/DEBIAN/control" -Encoding utf8NoBOM
  @'
[Desktop Entry]
Type=Application
Name=TermFold
Exec=/opt/termfold/TermFold
Icon=termfold
Terminal=false
Categories=Development;Utility;
StartupWMClass=termfold
'@ | Set-Content "$stage/usr/share/applications/termfold.desktop" -Encoding utf8NoBOM
  @'
#!/bin/sh
exec /opt/termfold/TermFold "$@"
'@ | Set-Content "$stage/usr/bin/termfold" -Encoding utf8NoBOM
  if (Test-Path $icon) {
    Copy-Item $icon "$stage/usr/share/icons/hicolor/512x512/apps/termfold.png"
    Copy-Item $icon "$stage/usr/share/pixmaps/termfold.png"
  }
  $directories = @($stage) + @(Get-ChildItem $stage -Directory -Recurse | ForEach-Object FullName)
  $files = @(Get-ChildItem $stage -File -Recurse | ForEach-Object FullName)
  & chmod 755 @directories
  if ($LASTEXITCODE -ne 0) { throw 'Directory chmod failed.' }
  & chmod 644 @files
  if ($LASTEXITCODE -ne 0) { throw 'File chmod failed.' }
  & chmod 755 "$app/TermFold" "$stage/usr/bin/termfold"
  if ($LASTEXITCODE -ne 0) { throw 'chmod failed.' }
  if (Test-Path "$app/host/TermFold.SessionHost") { & chmod 755 "$app/host/TermFold.SessionHost"; if ($LASTEXITCODE -ne 0) { throw 'Host chmod failed.' } }
  if (Test-Path "$app/cli/termfold") { & chmod 755 "$app/cli/termfold"; if ($LASTEXITCODE -ne 0) { throw 'CLI chmod failed.' } }
  & dpkg-deb --root-owner-group --build $stage "$dist/TermFold-$Version-$Runtime.deb"
  if ($LASTEXITCODE -ne 0) { throw 'dpkg-deb failed.' }
  & tar -czf "$dist/TermFold-$Version-$Runtime.tar.gz" -C $app .
  if ($LASTEXITCODE -ne 0) { throw 'tar failed.' }

  # Fedora / RHEL / openSUSE install the same self-contained tree through rpm.
  $rpmTop = Join-Path ([IO.Path]::GetTempPath()) ("termfold-rpm-" + [guid]::NewGuid().ToString('N'))
  New-Item -ItemType Directory -Force "$rpmTop/SPECS", "$rpmTop/SOURCES", "$rpmTop/BUILD", "$rpmTop/BUILDROOT", "$rpmTop/RPMS", "$rpmTop/SRPMS" | Out-Null
  $rpmFiles = @('/opt/termfold', '/usr/bin/termfold', '/usr/share/applications/termfold.desktop')
  if (Test-Path "$stage/usr/share/icons/hicolor/512x512/apps/termfold.png") { $rpmFiles += '/usr/share/icons/hicolor/512x512/apps/termfold.png' }
  if (Test-Path "$stage/usr/share/pixmaps/termfold.png") { $rpmFiles += '/usr/share/pixmaps/termfold.png' }
  $rpmFileList = $rpmFiles -join [Environment]::NewLine
  @"
Name: termfold
Version: $numericVersion
Release: $rpmRelease
Summary: TermFold terminal workspace
# TermFold is LGPL-3.0-or-later; rpm requires the tag to be present.
License: LGPL-3.0-or-later
BuildArch: $rpmArch
# The payload is self-contained; scanning the bundled .so files only invents dependencies.
AutoReqProv: no
Requires: glibc >= 2.17, libgcc, libstdc++, openssl-libs, libicu, zlib, fontconfig, freetype, libX11, libICE, libSM

%description
TermFold terminal workspace.

%install
mkdir -p %{buildroot}
cp -a %{_sourcedir}/opt %{buildroot}/
cp -a %{_sourcedir}/usr %{buildroot}/

%files
$rpmFileList
"@ | Set-Content "$rpmTop/SPECS/termfold.spec" -Encoding utf8NoBOM
  & rpmbuild -bb --define "_topdir $rpmTop" --define "_sourcedir $stage" "$rpmTop/SPECS/termfold.spec"
  if ($LASTEXITCODE -ne 0) { throw 'rpmbuild failed.' }
  $built = Get-ChildItem "$rpmTop/RPMS" -Filter '*.rpm' -Recurse | Select-Object -First 1
  if (-not $built) { throw 'rpmbuild produced no package.' }
  Copy-Item $built.FullName "$dist/TermFold-$Version-$Runtime.rpm"

  # Arch installs the same tree as a pacman package: a tar with .PKGINFO and a .MTREE index.
  $pkgRoot = Join-Path ([IO.Path]::GetTempPath()) ("termfold-pkg-" + [guid]::NewGuid().ToString('N'))
  New-Item -ItemType Directory -Force $pkgRoot | Out-Null
  Copy-Item "$stage/opt" $pkgRoot -Recurse
  Copy-Item "$stage/usr" $pkgRoot -Recurse
  $installedSize = [long]((Get-ChildItem $pkgRoot -File -Recurse | Measure-Object -Property Length -Sum).Sum)
  @"
# Generated by TermFold packaging; do not edit.
pkgname = termfold
pkgbase = termfold
pkgver = $pkgVersion
pkgdesc = TermFold terminal workspace
url = https://github.com/AtomUICommunity/TermFold
builddate = $([DateTimeOffset]::UtcNow.ToUnixTimeSeconds())
packager = TermFold <noreply@github.com>
size = $installedSize
arch = $rpmArch
license = LGPL-3.0-or-later
depend = glibc
depend = gcc-libs
depend = libx11
depend = libice
depend = libsm
depend = fontconfig
depend = freetype2
depend = openssl
depend = icu
depend = zlib
"@ | Set-Content "$pkgRoot/.PKGINFO" -Encoding utf8NoBOM
  Push-Location $pkgRoot
  try {
    & bsdtar -czf .MTREE --format=mtree --options="!all,use-set,type,uid,gid,mode,time,size,md5,sha256,link" .PKGINFO opt usr
    if ($LASTEXITCODE -ne 0) { throw 'bsdtar .MTREE failed.' }
    & bsdtar -cf package.tar .PKGINFO .MTREE opt usr
    if ($LASTEXITCODE -ne 0) { throw 'bsdtar package failed.' }
    & zstd -q -T0 -10 -f package.tar -o "$dist/TermFold-$Version-$Runtime.pkg.tar.zst"
    if ($LASTEXITCODE -ne 0) { throw 'zstd failed.' }
  } finally { Pop-Location }
} elseif ($Runtime.StartsWith('osx-')) {
  if (-not $IsMacOS) { throw 'Build macOS packages on macOS.' }
  $stage = Join-Path ([IO.Path]::GetTempPath()) ("termfold-macos-" + [guid]::NewGuid().ToString('N'))
  $contents = Join-Path $stage 'TermFold.app/Contents'
  $macos = Join-Path $contents 'MacOS'
  $resources = Join-Path $contents 'Resources'
  New-Item -ItemType Directory -Force $macos, $resources | Out-Null
  Copy-Item "$publish/*" $macos -Recurse
  if (Test-Path $icon) {
    $iconset = Join-Path ([IO.Path]::GetTempPath()) ("termfold-" + [guid]::NewGuid().ToString('N') + '.iconset')
    try {
      New-Item -ItemType Directory -Force $iconset | Out-Null
      foreach ($size in 16, 32, 128, 256, 512) {
        & sips -z $size $size $icon --out (Join-Path $iconset "icon_${size}x${size}.png") | Out-Null
        $double = $size * 2
        & sips -z $double $double $icon --out (Join-Path $iconset "icon_${size}x${size}@2x.png") | Out-Null
      }
      & iconutil -c icns $iconset -o (Join-Path $resources 'app.icns')
      if ($LASTEXITCODE -ne 0) { throw 'iconutil failed.' }
    } catch { Write-Warning "Skipping the macOS icon: $_" }
    finally { if (Test-Path $iconset) { Remove-Item $iconset -Recurse -Force } }
  }
  # CFBundleVersion only accepts dot-separated numbers; the full version stays in GetInfoString.
  @"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>TermFold</string>
  <key>CFBundleDisplayName</key><string>TermFold</string>
  <key>CFBundleIdentifier</key><string>com.github.barryyue.termfold</string>
  <key>CFBundleVersion</key><string>$numericVersion</string>
  <key>CFBundleShortVersionString</key><string>$numericVersion</string>
  <key>CFBundleGetInfoString</key><string>TermFold $Version</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleExecutable</key><string>TermFold</string>
  <key>CFBundleIconFile</key><string>app</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.developer-tools</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
"@ | Set-Content (Join-Path $contents 'Info.plist') -Encoding utf8NoBOM
  # Portable archive of the bundle. tar keeps the executable bit and the .app layout, so extracting
  # it anywhere gives a runnable application without an installer.
  & tar -czf "$dist/TermFold-$Version-$Runtime.tar.gz" -C $stage TermFold.app
  if ($LASTEXITCODE -ne 0) { throw 'tar failed.' }
  # Disk image for first-time installs, with the usual drag-to-Applications shortcut.
  try { New-Item -ItemType SymbolicLink -Path (Join-Path $stage 'Applications') -Target '/Applications' | Out-Null }
  catch { Write-Warning "Skipping the Applications shortcut: $_" }
  # hdiutil fails now and then with "Resource busy" on hosted macOS runners, while a background scan
  # still holds the freshly written bundle. It succeeds on a retry, so try a few times before failing.
  for ($attempt = 1; ; $attempt++) {
    & hdiutil create -volname "TermFold $Version" -srcfolder $stage -ov -format UDZO "$dist/TermFold-$Version-$Runtime.dmg"
    if ($LASTEXITCODE -eq 0) { break }
    if ($attempt -ge 5) { throw 'hdiutil failed.' }
    Write-Warning "hdiutil failed (attempt $attempt); retrying in $(5 * $attempt)s."
    Start-Sleep -Seconds (5 * $attempt)
  }
} else {
  throw "Unsupported runtime: $Runtime"
}
Get-ChildItem $dist -File | Where-Object { $_.Name -like "TermFold-$Version-$Runtime*" -and $_.Extension -in @('.exe', '.deb', '.rpm', '.zst', '.zip', '.dmg', '.gz') } | ForEach-Object {
  $sha = [System.Security.Cryptography.SHA256]::Create()
  try {
    $stream = [System.IO.File]::OpenRead($_.FullName)
    try {
      $hash = ([System.BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '').ToLowerInvariant()
    } finally {
      $stream.Dispose()
    }
  } finally {
    $sha.Dispose()
  }
  [System.IO.File]::WriteAllText($_.FullName + '.sha256', "$hash  $($_.Name)`n", [System.Text.UTF8Encoding]::new($false))
}
