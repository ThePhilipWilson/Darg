# Samples the drive's load every few seconds and writes one line each to a log, so a machine-wide freeze of the test
# hosts (WOR-0472: 74 s in AutoSyncCardTests with two suites running, D: 100% busy at a queue of 1 to 2) can be set
# against what the disk was doing and which process was writing. Run it detached beside the suites:
#   pwsh -NoProfile -File tools/perf/disk-watch.ps1 -Log $env:TEMP\disk-watch.log -Minutes 60
# Each line: time, busy %, queue, average seconds per transfer / read / write (the number that says a disk is stalling:
# a queue says how many wait, latency says how long), the three processes writing most (bytes/s) and the three doing most\n# file operations (data + other ops/s: opens, creates, closes, metadata; WOR-0475: byte rates missed what held D:, since\n# Microsoft Defender's MsMpEng did ~21,000 other ops/s against a test host's 10,000 while writing under 0.05 MB/s).
# A gap between two lines longer than the interval means this sampler was held too.
param([string]$Log = (Join-Path $env:TEMP 'disk-watch.log'), [string]$Drive = 'd:', [double]$Minutes = 60, [int]$Every = 2)
$ErrorActionPreference = 'Stop'
$end = (Get-Date).AddMinutes($Minutes)
while ((Get-Date) -lt $end) {
    $sets = Get-Counter -Counter '\PhysicalDisk(*)\% Idle Time', '\PhysicalDisk(*)\Current Disk Queue Length',
        '\PhysicalDisk(*)\Avg. Disk sec/Transfer', '\PhysicalDisk(*)\Avg. Disk sec/Read', '\PhysicalDisk(*)\Avg. Disk sec/Write',
        '\Process(*)\IO Write Bytes/sec', '\Process(*)\IO Data Operations/sec', '\Process(*)\IO Other Operations/sec' -SampleInterval $Every -MaxSamples 1 -ErrorAction SilentlyContinue
    $s = @($sets.CounterSamples)
    $mine = @($s | Where-Object { $_.Path -like '*physicaldisk*' -and ($_.InstanceName -split ' ') -contains $Drive })
    $v = { param($n) ($mine | Where-Object { $_.Path -like "*$n" } | Select-Object -First 1).CookedValue }
    $top = $s | Where-Object { $_.Path -like '*process(*io write bytes/sec' -and $_.InstanceName -notin '_total', 'idle' -and $_.CookedValue -gt 0 } |
        Sort-Object CookedValue -Descending | Select-Object -First 3 | ForEach-Object { '{0} {1:N1} MB/s' -f $_.InstanceName, ($_.CookedValue / 1MB) }
    # operations a second by process name (instances like testhost#3 are one name)
    $ops = $s | Where-Object { $_.Path -like '*process(*io data operations/sec' -or $_.Path -like '*process(*io other operations/sec' } |
        Where-Object { $_.InstanceName -notin '_total', 'idle' } | Group-Object { $_.InstanceName -replace '#\d+$', '' } |
        ForEach-Object { [pscustomobject]@{ Name = $_.Name; Ops = ($_.Group | Measure-Object CookedValue -Sum).Sum } } |
        Sort-Object Ops -Descending | Select-Object -First 3 | ForEach-Object { '{0} {1:N0} ops/s' -f $_.Name, $_.Ops }
    '{0:HH:mm:ss} busy {1:N0}% queue {2:N0} xfer {3:N3}s read {4:N3}s write {5:N3}s | {6} | ops {7}' -f (Get-Date), (100 - (& $v 'idle time')), (& $v 'queue length'),
        (& $v 'sec/transfer'), (& $v 'sec/read'), (& $v 'sec/write'), ($top -join '; '), ($ops -join '; ') | Add-Content -LiteralPath $Log
}
