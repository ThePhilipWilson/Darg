# Adds up disk transfer time by process from a disk-trace.ps1 run (WOR-0510).
#   pwsh -NoProfile -File tools/perf/disk-trace-summary.ps1 -Out <the -Out folder of disk-trace.ps1>
# Reads the tracerpt CSV (default %TEMP%\disk-trace-events.csv) once, streaming: DiskIo Read/Write rows give the disk,
# the transfer's size, its response time (HighResResponseTime, in ticks of the trace's clock, 100 ns here) and the
# issuing thread; Thread rows give thread -> process id, Process rows give process id -> image name. Then, per process,
# the transfers on -Drive's disk inside the windows of probes.csv that took -SlowSeconds or more (the slow windows)
# against all the others. Prints and writes <Out>\by-process.txt.
param([Parameter(Mandatory)][string]$Out, [string]$Csv = (Join-Path $env:TEMP 'disk-trace-events.csv'),
      [string]$Drive = 'D:', [double]$SlowSeconds = 2, [int]$Top = 12, [double]$SlowTransferMs = 1000)
$ErrorActionPreference = 'Stop'
$disk = (Get-Partition -DriveLetter $Drive.TrimEnd(':')).DiskNumber
$probes = @(Import-Csv (Join-Path $Out 'probes.csv') | ForEach-Object {
    $s = [datetime]::Parse($_.Start, [Globalization.CultureInfo]::CurrentCulture); [pscustomobject]@{ From = $s.ToFileTime(); To = $s.AddSeconds([double]$_.Seconds).ToFileTime(); Seconds = [double]$_.Seconds } })
$slow = @($probes | Where-Object Seconds -ge $SlowSeconds)
$tickPerMs = 10000.0   # the header's clock: 10,000,000 ticks a second
$thread = @{}; $name = @{}; $xfers = [System.Collections.Generic.List[object]]::new()
$r = [IO.File]::OpenText($Csv)
try {
    while ($null -ne ($l = $r.ReadLine())) {
        $f = $l.TrimStart()
        if ($f.StartsWith('DiskIo,')) {
            $p = $f.Split(',')
            if ($p.Count -lt 28) { continue }
            $kind = $p[1].Trim(); if ($kind -ne 'Read' -and $kind -ne 'Write') { continue }
            if ([int]$p[19].Trim() -ne $disk) { continue }
            $xfers.Add([pscustomobject]@{ T = [long]$p[16].Trim(); Bytes = [long]$p[21].Trim(); Ticks = [long]$p[26].Trim(); Tid = [Convert]::ToInt64($p[27].Trim()) })
        } elseif ($f.StartsWith('Thread,')) {
            $p = $f.Split(',')
            $k = $p[1].Trim()
            if ($k -in 'Start', 'DCStart', 'DCEnd' -and $p.Count -gt 20) { $thread[[Convert]::ToInt64($p[20].Trim().Replace('0x', ''), 16)] = [Convert]::ToInt64($p[19].Trim().Replace('0x', ''), 16) }
        } elseif ($f.StartsWith('Process,')) {
            $p = $f.Split(',')
            $k = $p[1].Trim()
            if ($k -in 'Start', 'DCStart', 'DCEnd' -and $p.Count -gt 27) { $name[[Convert]::ToInt64($p[20].Trim().Replace('0x', ''), 16)] = $p[27].Trim().Trim('"') }
        }
    }
} finally { $r.Close() }
function In-Windows($t, $w) { foreach ($x in $w) { if ($t -ge $x.From -and $t -le $x.To) { return $true } }; $false }
$fast = @($probes | Where-Object Seconds -lt $SlowSeconds)
$rows = foreach ($x in $xfers) {
    $pid2 = $thread[$x.Tid]; $n = if ($null -ne $pid2 -and $name.ContainsKey($pid2)) { $name[$pid2] } else { "tid $($x.Tid)" }
    [pscustomobject]@{ T = $x.T; Name = $n; Ms = $x.Ticks / $tickPerMs; Bytes = $x.Bytes; Slow = (In-Windows $x.T $slow); Fast = (In-Windows $x.T $fast) }
}
function Sum($set, $label) {
    "$label ($($set.Count) transfers, $([math]::Round(($set | Measure-Object Ms -Sum).Sum / 1000, 2)) s of transfer time, $([math]::Round(($set | Measure-Object Bytes -Sum).Sum / 1MB, 1)) MB)"
    $set | Group-Object Name | ForEach-Object { [pscustomobject]@{ Process = $_.Name; Transfers = $_.Count; Seconds = [math]::Round(($_.Group | Measure-Object Ms -Sum).Sum / 1000, 3); MB = [math]::Round(($_.Group | Measure-Object Bytes -Sum).Sum / 1MB, 1); LongestMs = [math]::Round(($_.Group | Measure-Object Ms -Maximum).Maximum, 1) } } |
        Sort-Object Seconds -Descending | Select-Object -First $Top | Format-Table -AutoSize | Out-String
}
$text = @("Disk $disk ($Drive); $($probes.Count) probes, $($slow.Count) of them $SlowSeconds s or more: " + (($probes | ForEach-Object Seconds) -join ' '))
$first = ($xfers | Measure-Object T -Minimum).Minimum; $last = ($xfers | Measure-Object T -Maximum).Maximum
$text += "Transfers on the disk span $([datetime]::FromFileTime($first).ToString('HH:mm:ss')) to $([datetime]::FromFileTime($last).ToString('HH:mm:ss')); probes ran $([datetime]::FromFileTime(($probes | Measure-Object From -Minimum).Minimum).ToString('HH:mm:ss')) to $([datetime]::FromFileTime(($probes | Measure-Object To -Maximum).Maximum).ToString('HH:mm:ss'))"
$text += Sum @($rows | Where-Object Slow) "Inside slow probe windows"
$text += Sum @($rows | Where-Object Fast) "Inside fast probe windows"
$text += Sum @($rows) "Whole trace"
$text += Sum @($rows | Where-Object { $_.Ms -ge $SlowTransferMs }) "Transfers that took $SlowTransferMs ms or more, anywhere in the trace"
$text += "Their times of day (count a minute): " + (($rows | Where-Object { $_.Ms -ge $SlowTransferMs } | Group-Object { [datetime]::FromFileTime($_.T).ToString('HH:mm') } | ForEach-Object { "$($_.Name) x$($_.Count)" }) -join '; ')
$text | Tee-Object (Join-Path $Out 'by-process.txt')




