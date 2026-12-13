param([Parameter(Mandatory)][string]$HostDll)
$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $HostDll).Path)
$flags = [Reflection.BindingFlags]'Instance,Public,NonPublic'
$server = $assembly.GetType('TermFold.SessionHost.Server', $true)
$dir = [IO.Directory]::CreateTempSubdirectory('termfold-recovery-').FullName
try {
    $log = [Activator]::CreateInstance($assembly.GetType('TermFold.SessionHost.HostLog'), $flags, $null, [object[]]@($dir,$true), $null)
    $log.Write('directory is not a writable log file')
    $logPath = Join-Path $dir 'test.log'
    $log = [Activator]::CreateInstance($assembly.GetType('TermFold.SessionHost.HostLog'), $flags, $null, [object[]]@([string]$logPath,$true), $null)
    function New-Server([string]$file) {
        $server.GetConstructors($flags)[0].Invoke([object[]]@('unused',0,$log.PSObject.BaseObject,[string]$file))
    }
    $row = '{"id":"a","name":"test","executable":"test","arguments":[],"workingDirectory":".","launch":{"environment":{},"arguments":[],"resumeArguments":[],"name":"test","executable":"test","workingDirectory":"."}}'
    $other = $row.Replace('"a"','"b"')
    $mixed = "[$row,42,null,$row,{},$other]"
    foreach ($sample in @('[broken','[null,42]','null','[]',$mixed)) {
        $path = Join-Path $dir ([guid]::NewGuid().ToString('N'))
        [IO.File]::WriteAllText($path,$sample)
        $instance = New-Server $path
        foreach ($name in 'LoadState','MarkDirty','SaveState','SaveState') {
            $server.GetMethod($name,$flags).Invoke($instance,$null)
        }
        $copies = @(Get-Item "$path.invalid-*" -ErrorAction SilentlyContinue)
        $saved = [IO.File]::ReadAllText($path)
        if ($sample -eq $mixed) {
            $rows = ConvertFrom-Json $saved -NoEnumerate
            if ((($rows.id | Sort-Object) -join ',') -ne 'a,b' -or $rows.state -ne 'exited' -or $rows.restoredFromState -ne $true) { throw "Mixed recovery failed: $saved $([IO.File]::ReadAllText($logPath))" }
        } elseif ($saved -ne '[]') { throw 'State not saved' }
        if ($sample -eq '[]') {
            if ($copies.Count) { throw 'Valid file backed up as invalid' }
        } elseif ($copies.Count -ne 1 -or [IO.File]::ReadAllText($copies[0].FullName) -cne $sample) { throw 'Original not preserved' }
        'PASS T05 recovery'
    }
    $path = Join-Path $dir 'retry.json'
    [IO.File]::WriteAllText($path,'[broken')
    $instance = New-Server $path
    $server.GetMethod('LoadState',$flags).Invoke($instance,$null)
    $server.GetMethod('MarkDirty',$flags).Invoke($instance,$null)
    $block = [IO.Directory]::CreateDirectory("$path.tmp")
    $save = $server.GetMethod('SaveState',$flags)
    $save.Invoke($instance,$null)
    if ([IO.File]::ReadAllText($path) -ne '[broken' -or [IO.File]::ReadAllText($logPath) -notmatch 'state save: (?!preserved)') { throw 'Failed write not diagnosed' }
    if ($block.FullName -ne (Join-Path $dir 'retry.json.tmp')) { throw 'Unexpected path' }
    $block.Delete()
    $save.Invoke($instance,$null)
    if ([IO.File]::ReadAllText($path) -ne '[]' -or [IO.Directory]::GetFiles($dir,'retry.json.invalid-*').Length -ne 1) { throw 'Retry failed' }
    'PASS T06 write failure and retry'
    $load = $server.GetMethod('LoadState',$flags)
    $path = Join-Path $dir 'legacy.json'
    $key = 'TF_TEST_' + [guid]::NewGuid().ToString('N')
    $fixture = ConvertFrom-Json $row
    $fixture.launch.environment = @{ $key = 'process'; "${key}_PROXY" = 'http://proxy.invalid'; "${key}_REMOVE" = '' }
    [IO.File]::WriteAllText($path,(ConvertTo-Json -InputObject @($fixture) -Depth 8))
    try {
        [Environment]::SetEnvironmentVariable($key,'process')
        foreach ($pass in 1,2) {
            $instance = New-Server $path
            $load.Invoke($instance,$null)
            $server.GetMethod('MarkDirty',$flags).Invoke($instance,$null)
            $save.Invoke($instance,$null)
            $records = ConvertFrom-Json ([IO.File]::ReadAllText($path)) -AsHashtable -NoEnumerate
            $envMap = $records[0].launch.environment
            if ($records.Count -ne 1 -or $envMap.Count -ne 2 -or $envMap.Contains($key) -or
                $envMap["${key}_PROXY"] -cne 'http://proxy.invalid' -or $envMap["${key}_REMOVE"] -cne '') { throw 'Legacy environment changed' }
        }
    } finally { [Environment]::SetEnvironmentVariable($key,$null) }
    'PASS legacy environment compatibility'
    foreach ($n in 100,1000,10000) {
        $path = Join-Path $dir "$n.json"
        $items = foreach ($i in 1..$n) { $row.Replace('"a"',('"'+$i+'"')) }
        [IO.File]::WriteAllText($path,'['+($items -join ',')+']')
        $instance = New-Server $path
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $start = [GC]::GetAllocatedBytesForCurrentThread()
        $load.Invoke($instance,$null)
        $loadBytes = [GC]::GetAllocatedBytesForCurrentThread() - $start
        $loadMs = $timer.Elapsed.TotalMilliseconds
        $server.GetMethod('MarkDirty',$flags).Invoke($instance,$null)
        $timer.Restart()
        $start = [GC]::GetAllocatedBytesForCurrentThread()
        $save.Invoke($instance,$null)
        $saveBytes = [GC]::GetAllocatedBytesForCurrentThread() - $start
        $saveMs = $timer.Elapsed.TotalMilliseconds
        $doc = [Text.Json.JsonDocument]::Parse([string][IO.File]::ReadAllText($path),[Text.Json.JsonDocumentOptions]::new())
        try {
            if ($doc.RootElement.GetArrayLength() -ne $n -or !$doc.RootElement[0].GetProperty('restoredFromState').GetBoolean()) { throw 'Roundtrip failed' }
        } finally { $doc.Dispose() }
        'PASS T07 n={0} load={1:F2}ms/{2}B save={3:F2}ms/{4}B' -f $n,$loadMs,$loadBytes,$saveMs,$saveBytes
    }
} finally {
    if ([IO.Path]::GetFileName($dir).StartsWith('termfold-recovery-') -and [IO.Path]::GetDirectoryName($dir) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        [IO.Directory]::Delete($dir,$true)
    }
}
