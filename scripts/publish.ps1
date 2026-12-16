param(
  [ValidateSet('win-x64','win-arm64','linux-x64','linux-arm64','osx-x64','osx-arm64')][string]$Runtime = 'win-x64',
  [switch]$SelfContained,
  [switch]$Aot,
  [string]$Version = ''
)
$ErrorActionPreference = 'Stop'
if ($Aot) {
  $sdkVersion = [version]((& dotnet --version).Trim())
  if ($sdkVersion -lt [version]'10.0.403') { throw "NativeAOT needs the patched .NET SDK 10.0.403 or later; current SDK is $sdkVersion." }
}
$root = Split-Path $PSScriptRoot -Parent
$mode = if ($Aot) { 'aot' } elseif ($SelfContained) { 'self-contained' } else { 'framework-dependent' }
$output = Join-Path $root "artifacts/TermFold-$Runtime-$mode"
$selfContainedValue = $SelfContained.IsPresent -or $Aot.IsPresent
$publishArgs = @('publish', (Join-Path $root 'src/TermFold.Desktop/TermFold.Desktop.csproj'), '-c', 'Release', '-r', $Runtime, '--self-contained', $selfContainedValue.ToString().ToLowerInvariant(), '-o', $output, '-v', 'minimal')
if ($Version) { $publishArgs += "-p:Version=$Version" }
if ($Aot) {
  $publishArgs += @('-p:PublishAot=true', '-p:PublishReadyToRun=false', '-p:PublishSingleFile=false', '-p:CopyOutputSymbolsToPublishDirectory=false', '-p:OptimizationPreference=Size')
}
else {
  # ReadyToRun + TieredPGO: measured -48% cold start (3597 ms -> 1814 ms) with no memory cost.
  # AOT builds are already native, so R2R is skipped there.
  $publishArgs += '-p:PublishReadyToRun=true'
  $publishArgs += '-p:TieredPGO=true'
}
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "Desktop publish failed for $Runtime ($mode)." }
# Strip debug symbols (.pdb, e.g. 100+ MB of libSkiaSharp/libHarfBuzzSharp PDBs) and unused Windows arch folders.
Get-ChildItem -Path $output -Recurse -Filter '*.pdb' -File | Remove-Item -Force
$unusedArches = if ($Runtime -eq 'win-x64') { @('arm64', 'x86') } elseif ($Runtime -eq 'win-arm64') { @('x64', 'x86') } else { @() }
foreach ($baseDir in @($output, (Join-Path $output 'host'), (Join-Path $output 'cli'))) {
  foreach ($unused in $unusedArches) {
    $p = Join-Path $baseDir $unused
    if (Test-Path $p) { Remove-Item -Recurse -Force $p }
  }
}
if ($Aot) { & "$PSScriptRoot/assert-native-publish.ps1" -Runtime $Runtime }
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') $output
Copy-Item (Join-Path $root 'LICENSE') $output
Copy-Item (Join-Path $root 'COPYING') $output
New-Item -ItemType Directory -Force (Join-Path $output 'licenses') | Out-Null
Copy-Item (Join-Path $root 'licenses/AtomUI-LICENSE.txt') (Join-Path $output 'licenses')
Set-Content -LiteralPath (Join-Path $output 'host/shutdown-supported') -Value '1' -Encoding ascii
Write-Host "Published: $output"
Write-Host "Run the package on the target OS; Linux and macOS NativeAOT must be published on the matching OS."
