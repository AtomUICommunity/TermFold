param(
  [Parameter(Mandatory)][string]$Version,
  [Parameter(Mandatory)][ValidateSet('stable','preview')][string]$Channel,
  [Parameter(Mandatory)][string]$Repository,
  # Where the release page lives now. Asset URLs keep -Repository, which old clients check; no client
  # checks or opens releaseUrl, so it can name the current repository. Defaults to -Repository.
  [string]$ReleaseRepository = '',
  [string]$PackageDirectory = '',
  [string]$SigningKeyPem = $env:UPDATE_SIGNING_PRIVATE_KEY,
  [switch]$RequireSignature
)
$ErrorActionPreference = 'Stop'
# The preview channel also carries stable versions: its clients read only preview.json, so without them a
# preview user would never be offered the release their preview led to.
if ($Version -notmatch '^\d+\.\d+\.\d+(-preview\.\d+)?$' -or ($Channel -eq 'stable' -and $Version.Contains('-'))) { throw 'Version/channel mismatch.' }
if ($Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw 'Invalid GitHub repository.' }
if (-not $ReleaseRepository) { $ReleaseRepository = $Repository }
if ($ReleaseRepository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw 'Invalid GitHub release repository.' }
# GitHub treats owner/repository case-insensitively, and the repository was renamed from "termfold"
# to "TermFold". Older clients compared the manifest URL case-sensitively, so publish the stable
# lower-case form: those clients keep validating, and current clients compare without case.
$Repository = $Repository.ToLowerInvariant()
if (-not $PackageDirectory) { $PackageDirectory = Join-Path $PSScriptRoot "../artifacts/releases/$Version/packages" }
$assets = @(Get-ChildItem $PackageDirectory -File | Where-Object { $_.Name -match "^TermFold-$([regex]::Escape($Version))-(win|linux|osx)-(x64|arm64)(-setup\.exe|\.deb|\.rpm|\.pkg\.tar\.zst|\.zip|\.dmg|\.tar\.gz)$" } | ForEach-Object {
  if ($_.Name -notmatch '-((win|linux|osx)-(x64|arm64))') { throw 'Missing runtime.' }
  [ordered]@{ runtime = $Matches[1]; fileName = $_.Name; url = "https://github.com/$Repository/releases/download/v$Version/$($_.Name)"; sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(); size = $_.Length }
})
# Every published runtime must carry a package the client can install, so a missing runner fails the
# release instead of shipping a channel that silently cannot update one platform.
foreach ($required in @(
  "TermFold-$Version-win-x64-setup.exe",
  "TermFold-$Version-win-x64.zip",
  "TermFold-$Version-linux-x64.deb",
  "TermFold-$Version-linux-x64.rpm",
  "TermFold-$Version-linux-x64.pkg.tar.zst",
  "TermFold-$Version-linux-x64.tar.gz"
  # macOS packages are optional: they build in a separate job (release.yml package-macos) that may
  # fail or finish later without holding up the Windows/Linux release.
)) {
  if ($required -notin $assets.fileName) { throw "Missing required package: $required" }
}
$manifest = [ordered]@{ schemaVersion = 1; channel = $Channel; version = $Version; releaseUrl = "https://github.com/$ReleaseRepository/releases/tag/v$Version"; assets = $assets }
if ([string]::IsNullOrWhiteSpace($SigningKeyPem)) {
  if ($RequireSignature) { throw 'Missing signing key: configure UPDATE_SIGNING_PRIVATE_KEY in repository secrets.' }
} else {
  $orderedAssets = ($assets | Sort-Object @{ Expression = { $_.runtime } }, @{ Expression = { $_.fileName } } | ForEach-Object {
    "$($_.runtime):$($_.fileName):$($_.sha256):$($_.size)"
  }) -join '|'
  $canonical = [System.Text.Encoding]::UTF8.GetBytes("1|$Channel|$Version|$orderedAssets")
  $ecdsa = [System.Security.Cryptography.ECDsa]::Create()
  try {
    $ecdsa.ImportFromPem($SigningKeyPem)
    $sig = $ecdsa.SignData($canonical, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
    $manifest.signature = [Convert]::ToBase64String($sig)
  } finally {
    $ecdsa.Dispose()
  }
}
$manifest | ConvertTo-Json -Depth 8 | Set-Content "$PackageDirectory/$Channel.json" -Encoding utf8NoBOM
