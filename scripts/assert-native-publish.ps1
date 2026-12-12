param([Parameter(Mandatory)][ValidateSet('win-x64','win-arm64','linux-x64','linux-arm64','osx-x64','osx-arm64')][string]$Runtime)
$ErrorActionPreference = 'Stop'
$publish = Join-Path (Split-Path $PSScriptRoot -Parent) "artifacts/TermFold-$Runtime-aot"
$suffix = if ($Runtime.StartsWith('win-')) { '.exe' } else { '' }
foreach ($entry in 'TermFold', 'host/TermFold.SessionHost', 'cli/termfold') {
  $path = Join-Path $publish "$entry$suffix"
  $file = Get-Item -LiteralPath $path
  if ($file.PSIsContainer -or $file.Length -eq 0) { throw "Missing native executable: $path" }
  # Native libraries (including Skia and PTY support) must remain in the payload.
  $managed = Get-ChildItem -LiteralPath $file.DirectoryName -File | Where-Object {
    $_.Name -match '(?i)(\.runtimeconfig\.json$|\.deps\.json$|^(lib)?(coreclr|hostfxr|hostpolicy)\.|^TermFold(\.SessionHost|\.Cli)?\.dll$)'
  }
  if ($managed) { throw "Unexpected managed publish files next to ${path}: $($managed.Name -join ', '). Clean the AOT output before retrying." }
  Write-Host "Verified Native AOT layout: $path ($($file.Length) bytes)"
}
