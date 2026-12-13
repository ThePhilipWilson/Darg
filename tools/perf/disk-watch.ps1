# Samples the drive's load every few seconds and writes one line each to a log, so a machine-wide freeze of the test
# hosts (WOR-0472: 74 s in AutoSyncCardTests with two suites running, D: 100% busy at a queue of 1 to 2) can be set
# against what the disk was doing and which process was writing. Run it detached beside the suites:
#   pwsh -NoProfile -File tools/perf/disk-watch.ps1 -Log $env:TEMP\disk-watch.log -Minutes 60
# Each line: time, busy %, queue, average seconds per transfer / read / write (the number that says a disk is stalling:
# a queue says how many wait, latency says how long), and the three processes writing most (bytes/s).
# A gap between two lines longer than the interval means this sampler was held too.
param([string]$Log = (Join-Path $env:TEMP 'disk-watch.log'), [string]$Drive = 'd:', [double]$Minutes = 60, [int]$Every = 2)
$ErrorActionPreference = 'Stop'
$end = (Get-Date).AddMinutes($Minutes)
while ((Get-Date) -lt $end) {
    $sets = Get-Counter -Counter '\PhysicalDisk(*)\% Idle Time', '\PhysicalDisk(*)\Current Disk Queue Length',
        '\PhysicalDisk(*)\Avg. Disk sec/Transfer', '\PhysicalDisk(*)\Avg. Disk sec/Read', '\PhysicalDisk(*)\Avg. Disk sec/Write',
        '\Process(*)\IO Write Bytes/sec' -SampleInterval $Every -MaxSamples 1 -ErrorAction SilentlyContinue
    $s = @($sets.CounterSamples)
    $mine = @($s | Where-Object { $_.Path -like '*physicaldisk*' -and ($_.InstanceName -split ' ') -contains $Drive })
    $v = { param($n) ($mine | Where-Object { $_.Path -like "*$n" } | Select-Object -First 1).CookedValue }
    $top = $s | Where-Object { $_.Path -like '*process(*io write bytes/sec' -and $_.InstanceName -notin '_total', 'idle' -and $_.CookedValue -gt 0 } |
        Sort-Object CookedValue -Descending | Select-Object -First 3 | ForEach-Object { '{0} {1:N1} MB/s' -f $_.InstanceName, ($_.CookedValue / 1MB) }
    '{0:HH:mm:ss} busy {1:N0}% queue {2:N0} xfer {3:N3}s read {4:N3}s write {5:N3}s | {6}' -f (Get-Date), (100 - (& $v 'idle time')), (& $v 'queue length'),
        (& $v 'sec/transfer'), (& $v 'sec/read'), (& $v 'sec/write'), ($top -join '; ') | Add-Content -LiteralPath $Log
}
