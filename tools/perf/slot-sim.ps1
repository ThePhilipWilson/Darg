# Do tools/test.ps1's machine-wide slots and commit wait hold up with many agents at once? (WOR-0299)
# Starts -Runs copies of the real tools/test.ps1 at once, each in a folder of its own (the per-folder lock is the
# real one), with the build and test work swapped for a stand-in that commits -MB megabytes for -HoldSeconds. The
# slots live in a private LOCALAPPDATA, so the real agents' slots are never touched. It reports, per run, how long
# it waited before its work started and how it ended, the most stand-ins running at once, and the machine's commit
# at the start and at its peak. -CommitPct sets DARG_TEST_COMMIT_PCT (a low one shows the wait for commit; a run
# that waits past -WaitMinutes gives up with exit 1, as test.ps1 does after 20 min).
#   pwsh -NoProfile -File tools/perf/slot-sim.ps1 -Runs 12 -Slots 2 -MB 1700 -HoldSeconds 20
#   pwsh -NoProfile -File tools/perf/slot-sim.ps1 -Runs 4 -CommitPct 1 -WaitMinutes 1
# First come, first served (WOR-0329): each run logs its ticket (the order it began waiting); the report says whether
# the stand-ins started in ticket order and how many runs gave up. -Runs 8 -Slots 2 -HoldSeconds 20 -WaitMinutes 1 -MB 50
# keeps the last runs waiting well past the minute while slots turn over, which none should give up on.
# Findings: docs/agent-build-cost.md.
param([int]$Runs = 12, [int]$Slots = 2, [int]$MB = 1700, [int]$HoldSeconds = 20, [int]$CommitPct = 85, [int]$WaitMinutes = 20, [int]$StaggerMs = 300)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot/../..").Path
$sim = Join-Path $repo ".shots/slot-sim/$(Get-Date -Format 'HHmmss')"
New-Item -ItemType Directory -Force $sim | Out-Null
$src = Get-Content -LiteralPath (Join-Path $repo 'tools/test.ps1') -Raw
$marker = "try {`r`n    dotnet build"
if (-not $src.Contains($marker)) { $marker = "try {`n    dotnet build" }
if (-not $src.Contains($marker)) { throw "test.ps1 no longer has the 'try { dotnet build' shape this simulation patches" }
$stub = "try {`n    & `$env:SIM_WORK; exit 0`n    dotnet build"
$work = Join-Path $sim 'work.ps1'
@'
$t0 = Get-Date
"$($env:SIM_ID) start $($t0.ToString('o')) ticket $($env:DARG_TEST_TICKET)" | Add-Content -LiteralPath $env:SIM_LOG
$b = New-Object byte[] ([int]$env:SIM_MB * 1MB)
for ($i = 0; $i -lt $b.Length; $i += 4096) { $b[$i] = 1 }
Start-Sleep -Seconds ([int]$env:SIM_HOLD)
"$($env:SIM_ID) end $((Get-Date).ToString('o'))" | Add-Content -LiteralPath $env:SIM_LOG
'@ | Set-Content -LiteralPath $work
$log = Join-Path $sim 'events.log'
$env:LOCALAPPDATA = Join-Path $sim 'localappdata'
New-Item -ItemType Directory -Force $env:LOCALAPPDATA | Out-Null
$env:DARG_TEST_SLOTS = "$Slots"; $env:DARG_TEST_COMMIT_PCT = "$CommitPct"
$env:SIM_WORK = "& '$work'"; $env:SIM_MB = "$MB"; $env:SIM_HOLD = "$HoldSeconds"; $env:SIM_LOG = $log
$env:SIM_WORK = $work
$procs = @()
$t0 = Get-Date
for ($i = 1; $i -le $Runs; $i++) {
    $dir = Join-Path $sim "r$i/tools"
    New-Item -ItemType Directory -Force $dir | Out-Null
    $src.Replace($marker, $stub) | Set-Content -LiteralPath (Join-Path $dir 'test.ps1')
    $env:SIM_ID = "r$i"
    $procs += [pscustomobject]@{ Id = "r$i"; T = Get-Date; P = Start-Process pwsh -ArgumentList @('-NoProfile', '-File', (Join-Path $dir 'test.ps1'), '-Unit', '-WaitMinutes', "$WaitMinutes") -NoNewWindow -PassThru -RedirectStandardOutput (Join-Path $sim "r$i.out") -RedirectStandardError (Join-Path $sim "r$i.err") }
    if ($StaggerMs -gt 0) { Start-Sleep -Milliseconds $StaggerMs }
}
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class C { [StructLayout(LayoutKind.Sequential)] struct PI { public uint cb; public UIntPtr CommitTotal, CommitLimit, CommitPeak, a, b, c, d, e, f, PageSize; public uint h, p, t; } [DllImport("psapi.dll")] static extern bool GetPerformanceInfo(out PI i, uint cb); public static long Now() { PI i; GetPerformanceInfo(out i, (uint)Marshal.SizeOf(typeof(PI))); return (long)i.CommitTotal * (long)i.PageSize; } }'
$c0 = [C]::Now(); $peak = $c0; $maxActive = 0
while (@($procs | Where-Object { -not $_.P.HasExited }).Count) {
    $now = [C]::Now(); if ($now -gt $peak) { $peak = $now }
    $active = 0
    if (Test-Path -LiteralPath $log) {
        $ev = @(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue)
        $active = @($ev | Where-Object { $_ -match ' start ' }).Count - @($ev | Where-Object { $_ -match ' end ' }).Count
    }
    if ($active -gt $maxActive) { $maxActive = $active }
    Start-Sleep -Milliseconds 200
}
"runs $Runs, slots $Slots, stand-in $MB MB for ${HoldSeconds}s, commit gate ${CommitPct}%, wait limit $WaitMinutes min"
$ev = @(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue)
$starts = @()
foreach ($p in $procs) {
    $line = $ev | Where-Object { $_ -match "^$($p.Id) start " } | Select-Object -First 1
    $s = $null; $tk = $null
    if ($line -match '^\S+ start (\S+) ticket (\d*)') { $s = [datetime]$Matches[1]; $tk = $Matches[2] -as [long] }
    if ($s) { $starts += [pscustomobject]@{ Id = $p.Id; Start = $s; Ticket = $tk } }
    $waited = if ($s) { '{0,6:N1} s' -f (($s - $p.T).TotalSeconds) } else { '   never' }
    "{0,-4} ticket {1,-4} waited {2}  exit {3}" -f $p.Id, $tk, $waited, $p.P.ExitCode
}
$byStart = @($starts | Sort-Object Start | ForEach-Object { $_.Ticket })
$byTicket = @($byStart | Sort-Object)
$gaveUp = @($procs | Where-Object { $_.P.ExitCode -ne 0 }).Count
"started in ticket order: $(if (($byStart -join ',') -eq ($byTicket -join ',')) { 'yes' } else { 'NO (' + ($byStart -join ', ') + ')' })"
"gave up or failed: $gaveUp of $Runs"
"most stand-ins at once: $maxActive"
"commit: start {0:N0} MB, peak {1:N0} MB, rise {2:N0} MB (the whole machine, so other agents count too)" -f ($c0 / 1MB), ($peak / 1MB), (($peak - $c0) / 1MB)
"total wall: {0:N0} s; files in $sim" -f ((Get-Date) - $t0).TotalSeconds
