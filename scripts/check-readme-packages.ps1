# Fails when the platform table in README.md and the packages of a release do not name the same files.
# The macOS build is optional and joins the release later, so its row is only compared when its packages are there;
# a README that names a macOS runtime which release.yml never builds fails either way.
param([Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$PackageDirectory,
    [string]$Readme = (Join-Path (Split-Path $PSScriptRoot -Parent) 'README.md'),
    [string]$Workflow = (Join-Path (Split-Path $PSScriptRoot -Parent) '.github/workflows/release.yml'))
$ErrorActionPreference = 'Stop'
$extensions = '-setup.exe', '.zip', '.deb', '.rpm', '.pkg.tar.zst', '.tar.gz', '.dmg'
$platforms = @{ '**Windows' = 'win-x64'; '**Linux' = 'linux-x64'; '**macOS' = 'osx-arm64' }
$built = [regex]::Matches((Get-Content $Workflow -Raw), 'runtime:\s*([a-z]+-[a-z0-9]+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
$problems = [System.Collections.Generic.List[string]]::new()
$tables = @{}
foreach ($line in Get-Content $Readme) {
    $platform = $platforms.Keys | Where-Object { $line.StartsWith("| $_") } | Select-Object -First 1
    if (-not $platform) { continue }
    $runtime = $platforms[$platform]
    foreach ($named in [regex]::Matches($line, '(?:win|linux|osx)-(?:x64|arm64)')) {
        if ($named.Value -ne $runtime) { $problems.Add("README names $($named.Value) in the $runtime row.") }
    }
    if (-not $tables.ContainsKey($runtime)) { $tables[$runtime] = [System.Collections.Generic.List[object]]::new() }
    $tables[$runtime].Add(@($extensions | Where-Object { $line.Contains($_) }))
}
foreach ($runtime in $platforms.Values) {
    if (-not $tables.ContainsKey($runtime)) { $problems.Add("README has no row for $runtime."); continue }
    if ($runtime -notin $built) { $problems.Add("README offers $runtime, which release.yml does not build.") }
    $prefix = "TermFold-$Version-$runtime"
    $files = @(Get-ChildItem $PackageDirectory -File | Where-Object { $_.Name.StartsWith($prefix) -and -not $_.Name.EndsWith('.sha256') } |
        ForEach-Object { $_.Name.Substring($prefix.Length) })
    if ($runtime.StartsWith('osx') -and $files.Count -eq 0) { continue }
    foreach ($listed in $tables[$runtime]) {
        $listed | Where-Object { $_ -notin $files } | ForEach-Object { $problems.Add("README lists $prefix$_, which was not built.") }
        $files | Where-Object { $_ -notin $listed } | ForEach-Object { $problems.Add("$prefix$_ was built, but the README does not list it.") }
    }
}
foreach ($runtime in $built) { if ($runtime -notin $platforms.Values) { $problems.Add("release.yml builds $runtime, which the README does not list.") } }
if ($problems.Count) { throw ("README and packages differ:`n" + ($problems -join "`n")) }
'README and packages agree.'
