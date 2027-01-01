# Darg's whole test suite (WOR-0127): builds everything (so a XAML or app compile error fails too), then runs
#   unit tests         tests/Darg.Core.Tests      Core, no UI
#   integration tests  tests/Darg.Desktop.Tests   the real app headless on a throwaway instance, fake claude; the whole
#                      suite as DARG_TEST_SHARDS processes at once (default 3; 1 for one), a -Filter run as one
# The integration tests leave a folder per test in .shots/integration/<test>: its instance, board files,
# fake-claude.jsonl (what each agent was started with and sent) and PNGs of what the window showed.
# Exits non-zero if anything fails, and if no test ran at all (a -Filter that matches nothing is a failure).
# One run per repo folder at a time: a second waits for the first (builds and .shots would collide), saying whose.
# Needs python on PATH (DARG_TEST_PYTHON to name another) for the fake claude.
#   pwsh -File tools/test.ps1                     everything
#   pwsh -File tools/test.ps1 -Unit               Core only (seconds)
#   pwsh -File tools/test.ps1 -Integration -Filter Send_back
#   pwsh -File tools/test.ps1 -Area sync,boards   only the tests of those areas (WOR-0505: tools/test-areas.json, docs/test-areas.md)
#   pwsh -File tools/test.ps1 -Changed            the areas this branch's changes touch (against -Base, default main); the whole suite when
#                                                 a change is to shared code, nothing when it is docs or cards only
# Output (WOR-0608): everything every step prints goes to a log, .shots/test-<time>-<pid>.log, whose path is printed first. What reaches
# the screen is short, since an agent re-reads it on every later turn: a build's errors and its warning count, a failing test's name,
# message and first stack lines, the totals per project. -Full prints it all as before, for a person at a terminal.
param([switch]$Full, [switch]$Unit, [switch]$Integration, [string]$Filter, [string[]]$Area, [switch]$Changed, [string]$Base = 'main', [int]$WaitMinutes = 20)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot/..").Path
if (-not $env:NUGET_PACKAGES) { $env:NUGET_PACKAGES = 'D:/nuget/packages' }
$both = -not $Unit -and -not $Integration
$logPath = Join-Path (New-Item -ItemType Directory -Force (Join-Path $repo '.shots')).FullName ("test-{0:yyyyMMdd-HHmmss}-{1}.log" -f (Get-Date), $PID)
Write-Host "Full log: $logPath"
# Runs a step, keeps every line in the log and returns them (the exit code in $script:stepExit); -Full also prints them.
function Invoke-Step([string]$title, [scriptblock]$run) {
    Add-Content -LiteralPath $logPath -Value "`n===== $title ====="
    $lines = @(& $run 2>&1 | ForEach-Object { "$_" })
    $script:stepExit = $LASTEXITCODE
    if ($lines.Count) { Add-Content -LiteralPath $logPath -Value $lines }
    if ($Full) { $lines | Write-Host }
    $lines
}
# A failed step the summary can't explain: its last lines.
function Show-Tail($lines, [int]$n = 15) { $lines | Where-Object { $_.Trim() } | Select-Object -Last $n | ForEach-Object { Write-Host "  $_" } }
# A trx's failures (name, message, first stack lines, at most $cap of them) and its totals.
function Show-Trx([string]$label, [string]$trx, [int]$cap = 15) {
    if (-not (Test-Path -LiteralPath $trx)) { return $false }
    $x = [xml](Get-Content -LiteralPath $trx -Raw); $c = $x.TestRun.ResultSummary.Counters
    $bad = @($x.TestRun.Results.UnitTestResult | Where-Object { $_.outcome -eq 'Failed' })
    foreach ($t in ($bad | Select-Object -First $cap)) {
        Write-Host "FAILED $($t.testName)" -ForegroundColor Red
        $e = $t.Output.ErrorInfo
        if ($e.Message) { ($e.Message -split "\r?\n" | Where-Object { $_.Trim() } | Select-Object -First 6) | ForEach-Object { Write-Host "    $_" } }
        if ($e.StackTrace) { ($e.StackTrace -split "\r?\n" | Where-Object { $_.Trim() } | Select-Object -First 3) | ForEach-Object { Write-Host "    $($_.Trim())" } }
    }
    if ($bad.Count -gt $cap) { Write-Host "... and $($bad.Count - $cap) more failed tests, named in the log" }
    Write-Host "${label}: $($c.total) tests, $($c.passed) passed, $($c.failed) failed, $($c.notExecuted) not run"
    $true
}
# WOR-0505: -Area / -Changed pick the tests (tools/test-select.ps1). $areaFilter is a dotnet test --filter expression run in place
# of the whole suite; null for the whole suite. Nothing to run (docs only) ends here, before any lock or build.
$areaFilter = $null
if ($Area -or $Changed) {
    if ($Filter) { Write-Host '-Filter names one test; -Area and -Changed pick by area. Use one.' -ForegroundColor Red; exit 1 }
    $sel = if ($Area) { & "$PSScriptRoot/test-select.ps1" -Area $Area } else { & "$PSScriptRoot/test-select.ps1" -Base $Base }
    if ($sel.Mode -eq 'None') { exit 0 }
    if ($sel.Mode -eq 'Areas') { $areaFilter = $sel.Filter }
}

# Whatever started this (the live copy's DARG_LIVE_*, a debug DARG_SECTION, DARG_HOME) stays out of the build and
# the tests: DARG_LIVE_TREE alone pulls HotAvalonia into the build. Kept: DARG_TEST_* and DARG_LIVE (Core's live test).
Get-ChildItem env: | Where-Object { $_.Name -match '^(DARG|WORKBENCH)_' -and $_.Name -notmatch '^DARG_TEST_' -and $_.Name -ne 'DARG_LIVE' } |
    ForEach-Object { Remove-Item -LiteralPath "env:$($_.Name)" }

# One run per folder: two at once fight over bin/ (MSB4018, a deps.json held by the other) and over .shots.
$shots = New-Item -ItemType Directory -Force (Join-Path $repo '.shots')
$lockPath = Join-Path $shots 'test.lock'
$lock = $null; $said = $false; $until = (Get-Date).AddMinutes($WaitMinutes)
while (-not $lock) {
    try {
        $lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'Read')
        $lock.SetLength(0)
        $me = [Text.Encoding]::UTF8.GetBytes("pid $PID, started $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')")
        $lock.Write($me, 0, $me.Length); $lock.Flush()
    } catch [IO.IOException] {
        $who = try { $r = [IO.File]::Open($lockPath, 'Open', 'Read', 'ReadWrite'); try { (New-Object IO.StreamReader($r)).ReadToEnd() } finally { $r.Dispose() } } catch { 'unknown' }
        if ((Get-Date) -gt $until) { Write-Host "Another test run has had this folder for $WaitMinutes min ($who). Giving up." -ForegroundColor Red; exit 1 }
        if (-not $said) { Write-Host "Another test run is going in this folder ($who); waiting for it to finish." -ForegroundColor Yellow; $said = $true }
        Start-Sleep -Seconds 2
    }
}

# And a few runs on the whole machine at a time (WOR-0170): each worktree is its own folder, so five agents ran five
# builds and suites at once (a suite alone peaks near 1.6 GB), beside two emulators, until Windows ran out of memory
# and the PC bluescreened. A run takes one of DARG_TEST_SLOTS slots (default 2), waiting for one, and then waits while
# the machine's committed memory is above DARG_TEST_COMMIT_PCT (default 85) percent of what it can commit, as it does
# again before the integration tests. A -Filter run (and an -Area / -Changed one, WOR-0505) takes no slot (WOR-0356): it is one process of a few tests, and QA
# agents checking one test sat up to 20 minutes behind two whole suites; it still waits on the memory and the disk.
# Slots go first come, first served (WOR-0329): a freed slot used to go to whichever waiter polled first, and one run
# gave up three times in a row after 20 minutes while slots kept changing hands. Each run takes a numbered ticket first
# (ticket-<n>.lock in the slots folder, n from ticket-counter), held open and deleted on close, so a killed run's ticket
# goes with it; only the waiter with no live ticket below its own tries for a slot, and drops its ticket once it has
# one. The wait gives up only after WaitMinutes with nothing moving: no slot changing hands, no place gained in line.
$slotDir = New-Item -ItemType Directory -Force (Join-Path $env:LOCALAPPDATA 'Darg\test-slots')
$slots = if ($env:DARG_TEST_SLOTS -as [int]) { [math]::Max(1, [int]$env:DARG_TEST_SLOTS) } else { 2 }
$slot = $null; $said = $null; $ticket = $null; $myNumber = 0
function Get-Ticket {
    $counter = Join-Path $slotDir 'ticket-counter'
    while ($true) {
        try {
            $f = [IO.File]::Open($counter, 'OpenOrCreate', 'ReadWrite', 'None')
            try {
                $text = (New-Object IO.StreamReader($f, [Text.Encoding]::UTF8, $false, 64, $true)).ReadToEnd().Trim()
                $n = 1 + ($text -as [long])
                $f.Position = 0; $f.SetLength(0)
                $b = [Text.Encoding]::UTF8.GetBytes("$n"); $f.Write($b, 0, $b.Length); $f.Flush()
                # The ticket file is made while the counter is still held, so no later number can exist without it:
                # made after, a run numbered n+1 could look between the two, see nothing below it and take the slot.
                $path = Join-Path $slotDir ('ticket-{0:D9}.lock' -f $n)
                $t = New-Object IO.FileStream($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read, 4096, [IO.FileOptions]::DeleteOnClose)
            } finally { $f.Dispose() }
            $me = [Text.Encoding]::UTF8.GetBytes("$repo, pid $PID, waiting since $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')")
            $t.Write($me, 0, $me.Length); $t.Flush()
            $script:myNumber = $n
            return $t
        } catch [IO.IOException] { Start-Sleep -Milliseconds (50 + (Get-Random -Maximum 100)) }
    }
}
function Get-Ahead {
    # Live tickets numbered below mine. A ticket file nobody holds (its run gone, its delete-on-close missed) is stale:
    # deleting it succeeds only then, since a live one is held without delete sharing.
    $ahead = 0
    foreach ($f in [IO.Directory]::GetFiles($slotDir, 'ticket-*.lock')) {
        $n = [IO.Path]::GetFileNameWithoutExtension($f).Substring(7) -as [long]
        if ($null -eq $n -or $n -ge $myNumber) { continue }
        try { [IO.File]::Delete($f); continue } catch { }
        if ([IO.File]::Exists($f)) { $ahead++ }
    }
    $ahead
}
function Get-Ordinal([int]$n) { $s = switch ($n % 100) { { $_ -in 11..13 } { 'th' } default { switch ($n % 10) { 1 { 'st' } 2 { 'nd' } 3 { 'rd' } default { 'th' } } } }; "$n$s" }
if (-not $Filter -and -not $areaFilter) { $ticket = Get-Ticket; $env:DARG_TEST_TICKET = "$myNumber" }
$slotUntil = (Get-Date).AddMinutes($WaitMinutes); $lastBusy = $null; $lastAhead = [int]::MaxValue
while (-not $slot -and -not $Filter -and -not $areaFilter) {
    $busy = @()
    $ahead = Get-Ahead
    $free = 0
    for ($i = 1; $i -le $slots -and -not $slot; $i++) {
        $path = Join-Path $slotDir "slot$i.lock"
        try {
            if ($ahead -eq 0) {
                $slot = [IO.File]::Open($path, 'OpenOrCreate', 'ReadWrite', 'Read')
                $slot.SetLength(0)
                $me = [Text.Encoding]::UTF8.GetBytes("$repo, pid $PID, started $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')")
                $slot.Write($me, 0, $me.Length); $slot.Flush()
            } else {
                # Not my turn: only see whether it is held (a holder shares it for reading alone, so this open fails).
                ([IO.File]::Open($path, 'OpenOrCreate', 'ReadWrite', 'ReadWrite')).Dispose(); $free++
            }
        } catch [IO.IOException] {
            $busy += try { $r = [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite'); try { (New-Object IO.StreamReader($r)).ReadToEnd() } finally { $r.Dispose() } } catch { 'unknown' }
        }
    }
    if ($slot) { $ticket.Dispose(); $ticket = $null; break }
    # Anything moving (a slot changing hands, a place gained) starts the give-up clock again.
    $busyKey = ($busy | Sort-Object) -join '|'
    if ($busyKey -ne $lastBusy -or $ahead -lt $lastAhead) { $slotUntil = (Get-Date).AddMinutes($WaitMinutes) }
    $place = Get-Ordinal ($ahead + 1)
    if ((Get-Date) -gt $slotUntil) { $ticket.Dispose(); $lock.Dispose(); Write-Host "No test slot on this machine has changed hands for $WaitMinutes min ($($busy -join '; ')), $place in line. Giving up." -ForegroundColor Red; exit 1 }
    if ($ahead -ne $lastAhead) {
        $why = if ($busy.Count) { "All $slots test slots on this machine are in use ($($busy -join '; '))" } else { "$free of $slots test slots on this machine are free" }
        $line = if ($ahead -eq 0) { "next in line" } else { "$place in line, $ahead waiting ahead of it" }
        Write-Host "$why; waiting, $line (ticket $myNumber)." -ForegroundColor Yellow
    }
    $lastBusy = $busyKey; $lastAhead = $ahead
    Start-Sleep -Seconds 1
}
if ($ticket) { $ticket.Dispose(); $ticket = $null }
$pct = if ($env:DARG_TEST_COMMIT_PCT -as [int]) { [int]$env:DARG_TEST_COMMIT_PCT } else { 85 }
function Wait-Memory {
    $said = $false; $until = (Get-Date).AddMinutes($WaitMinutes); $failed = 0
    $inject = if ($env:DARG_TEST_WMI_FAILS -as [int]) { [int]$env:DARG_TEST_WMI_FAILS } else { 0 }   # a test makes the first n readings throw
    while ($true) {
        # WOR-0411/WOR-0443: on a loaded machine WMI can refuse a read ("Call was canceled by the message filter"). That is
        # no reading: look again a few times, then take it as not over the threshold. It never ends the run.
        try {
            if ($inject -gt 0) { $inject--; throw 'Call was canceled by the message filter (injected by DARG_TEST_WMI_FAILS)' }
            $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        } catch {
            $failed++
            if ($failed -ge 5) { Write-Host "Couldn't read the machine's memory 5 times ($($_.Exception.Message)); going on as if it were under $pct%." -ForegroundColor Yellow; return }
            Start-Sleep -Seconds 2; continue
        }
        $failed = 0
        $used = 100 * ($os.TotalVirtualMemorySize - $os.FreeVirtualMemory) / $os.TotalVirtualMemorySize
        if ($used -le $pct) { return }
        if ((Get-Date) -gt $until) { if ($slot) { $slot.Dispose() }; $lock.Dispose(); Write-Host ("The machine's memory has been {0:N0}% committed (over {1}%) for too long. Giving up: see what's using it (an emulator, other agents' builds)." -f $used, $pct) -ForegroundColor Red; exit 1 }
        if (-not $said) { Write-Host ("The machine's memory is {0:N0}% committed (over {1}%); waiting for some to be freed." -f $used, $pct) -ForegroundColor Yellow; $said = $true }
        Start-Sleep -Seconds 5
    }
}
# And while the drive the tests write to is saturated (WOR-0388). The tests' folders, builds and fake agents all write
# to the repo's drive (D: here, a SATA hard disk): two whole suites are six test hosts, and a filtered run or two more
# on top (they take no slot) turned one card-file write into a 125 s stall in AutoSyncCardTests. So every run, filtered
# or not, waits at both gates while that drive is saturated over a few seconds, read as MachineLoad reads it
# (PhysicalDisk's % Idle Time and Current Disk Queue Length): busier than DARG_TEST_DISK_PCT percent (default 90; 0 for
# never) with DARG_TEST_DISK_QUEUE or more requests waiting on average (default 8), and starts once it drops. Busy alone
# says nothing on a hard disk: one suite (4 test hosts) keeps D: at 99-100% busy with a queue of 1 to 12, averaging 5;
# 14 test hosts made it 16.7. Slow is not unsafe, as memory is: after WaitMinutes it goes ahead anyway, saying so.
# A queue is also the wrong number for the freeze of 2026-12-13 (WOR-0472): two suites, six test hosts held 36 to 77 s at
# once on a git commit, D: 100% busy at a queue of 1 to 2. The same `git add` and `commit` of 20 small files took 0.15 s
# on C: and 4 to 180 s on D: while suites ran (not fsync: `core.fsync=none` took the same 6.8 s against 7.1 s), and the
# disk's own latency counter read only 0.15 to 0.3 s in a 45 s stall. So a drive that is busy is also saturated when a
# probe of what git does, 20 small files created write-through and deleted, takes DARG_TEST_DISK_PROBE seconds (default 2;
# 0.06 to 0.5 s when it answers, 3 to 20 s in a stall) whatever its queue. The probe runs only once the drive is over
# the busy line. tools/perf/disk-watch.ps1 logs the counters and the processes writing most beside a run, to set against
# stalls.log. DARG_TEST_DISK_READING names a file holding "busy queue [probe seconds]" (e.g. "97 3" or "99 1 6") to read
# instead, for tools/perf/slot-sim.ps1.
$diskPct = if ($env:DARG_TEST_DISK_PCT -as [int]) { [int]$env:DARG_TEST_DISK_PCT } elseif ($env:DARG_TEST_DISK_PCT -eq '0') { 0 } else { 90 }
$diskQueue = if ($env:DARG_TEST_DISK_QUEUE -as [double]) { [double]$env:DARG_TEST_DISK_QUEUE } else { 8 }
$diskProbe = if ($env:DARG_TEST_DISK_PROBE -as [double]) { [double]$env:DARG_TEST_DISK_PROBE } else { 2 }
$drive = ([IO.Path]::GetPathRoot($repo)).TrimEnd('\', '/').ToLowerInvariant()   # "d:"
$diskUnread = $false
# seconds to create and delete 20 small files write-through on the repo's drive: what a git commit does, timed
function Measure-DiskProbe {
    $dir = Join-Path $repo ".shots/disk-probe-$PID"
    try {
        [void](New-Item -ItemType Directory -Force $dir)
        $sw = [Diagnostics.Stopwatch]::StartNew()
        1..20 | ForEach-Object {
            $f = [IO.FileStream]::new("$dir/p$_", [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None, 4096, [IO.FileOptions]::WriteThrough)
            try { $f.Write([byte[]]::new(2000), 0, 2000) } finally { $f.Dispose() }
        }
        1..20 | ForEach-Object { [IO.File]::Delete("$dir/p$_") }
        $sw.Elapsed.TotalSeconds
    } catch { 0 } finally { try { [IO.Directory]::Delete($dir, $true) } catch { } }
}
function Read-Disk {
    if ($env:DARG_TEST_DISK_READING) {
        $parts = "$(try { Get-Content -LiteralPath $env:DARG_TEST_DISK_READING -Raw } catch { '' })".Trim() -split '\s+'
        if ($null -eq ($parts[0] -as [double])) { return $null }
        return [pscustomobject]@{ Busy = [double]$parts[0]; Queue = [double]($parts[1] -as [double]); Probe = [double]($parts[2] -as [double]) }
    }
    if ($script:diskUnread -or -not $IsWindows) { return $null }
    try {
        $sets = Get-Counter -Counter '\PhysicalDisk(*)\% Idle Time', '\PhysicalDisk(*)\Current Disk Queue Length' -SampleInterval 1 -MaxSamples 3 -ErrorAction Stop
        # the physical disk holding the drive: instance "0 d:", or "2 e: f:" for a disk with two
        $mine = @($sets | ForEach-Object { $_.CounterSamples } | Where-Object { ($_.InstanceName -split ' ') -contains $drive })
        $idle = @($mine | Where-Object { $_.Path -like '*idle time' } | ForEach-Object CookedValue)
        $queue = @($mine | Where-Object { $_.Path -like '*queue length' } | ForEach-Object CookedValue)
        if (-not $idle.Count) { throw "no disk counter for $drive" }
        [pscustomobject]@{ Busy = [math]::Clamp(100 - ($idle | Measure-Object -Average).Average, 0, 100); Queue = ($queue | Measure-Object -Average).Average; Probe = $null }
    } catch {
        $script:diskUnread = $true
        Write-Host "Couldn't read drive $($drive.ToUpperInvariant())'s load ($($_.Exception.Message)); not waiting on it." -ForegroundColor Yellow
        $null
    }
}
function Wait-Disk {
    if ($diskPct -le 0) { return }
    $said = $null; $until = (Get-Date).AddMinutes($WaitMinutes); $name = $drive.ToUpperInvariant()
    while ($true) {
        $d = Read-Disk
        if (-not $d) { return }
        if ($null -eq $d.Probe) { $d.Probe = if ($d.Busy -gt $diskPct -and $d.Queue -lt $diskQueue) { Measure-DiskProbe } else { 0 } }
        $now = "{0:N0}% busy, queue {1:N1}, {2:N1} s to write 20 small files" -f $d.Busy, $d.Queue, $d.Probe
        if ($d.Busy -le $diskPct -or ($d.Queue -lt $diskQueue -and $d.Probe -lt $diskProbe)) {
            if ($said) { Write-Host "Drive $name is down to $now; starting." -ForegroundColor Yellow }
            return
        }
        if ((Get-Date) -gt $until) { Write-Host "Drive $name has been saturated (over $diskPct% busy, queue $diskQueue or more or $diskProbe s to write 20 small files) for $WaitMinutes min ($now); going ahead anyway." -ForegroundColor Yellow; return }
        if (-not $said -or ((Get-Date) - $said).TotalSeconds -ge 60) {
            Write-Host "Drive $name is $now (over $diskPct% and $diskQueue waiting or $diskProbe s to write 20 small files: other test runs are saturating it); waiting for it to drop." -ForegroundColor Yellow
            $said = Get-Date
        }
        if ($env:DARG_TEST_DISK_READING) { Start-Sleep -Seconds 1 } else { Start-Sleep -Seconds 2 }
    }
}
# Runs start one at a time (WOR-0474). The memory and disk readings above are taken before a run has used anything, so twelve
# runs that all start in one second read the same quiet machine, all pass, and all ramp to ~1.7 GB together: past the commit
# limit, the very thing the memory wait is for. So the check is made holding admit.lock, and when other runs are going the
# lock is kept DARG_TEST_STAGGER_SECONDS (default 10; 0 off) after it passes, long enough for this run's build to show up in
# the next one's reading. Alone, nothing is added. The wait for the lock counts against WaitMinutes and then goes ahead.
$stagger = if ($env:DARG_TEST_STAGGER_SECONDS -match '^\d+$') { [int]$env:DARG_TEST_STAGGER_SECONDS } else { 10 }
function Get-Peers {
    # Other runs going on this machine: slot files held by someone else (mine is held by me, so it is taken off).
    $held = 0
    foreach ($f in [IO.Directory]::GetFiles($slotDir, 'slot*.lock')) {
        try { ([IO.File]::Open($f, 'Open', 'ReadWrite', 'ReadWrite')).Dispose() } catch [IO.IOException] { $held++ } catch { }
    }
    [math]::Max(0, $held - $(if ($slot) { 1 } else { 0 }))
}
function Enter-Admission {
    $path = Join-Path $slotDir 'admit.lock'; $until = (Get-Date).AddMinutes($WaitMinutes)
    while ((Get-Date) -lt $until) {
        try { return [IO.File]::Open($path, 'OpenOrCreate', 'ReadWrite', 'None') } catch [IO.IOException] { Start-Sleep -Milliseconds (100 + (Get-Random -Maximum 200)) }
    }
    $null
}
function Exit-Admission($h) {
    if (-not $h) { return }
    if ($stagger -gt 0 -and (Get-Peers) -gt 0) { Start-Sleep -Seconds $stagger }
    $h.Dispose()
}
function Wait-Load { $h = Enter-Admission; try { Wait-Memory; Wait-Disk } finally { Exit-Admission $h } }
$admit = Enter-Admission
Wait-Memory
if ($env:DARG_TEST_STOP_AFTER_MEMORY) { Write-Host 'Memory wait done.'; if ($slot) { $slot.Dispose() }; $lock.Dispose(); exit 0 }   # for TestScriptGivesUpTests
Wait-Disk
Exit-Admission $admit
if ($env:DARG_TEST_STOP_AFTER_DISK) { Write-Host 'Disk wait done.'; if ($slot) { $slot.Dispose() }; $lock.Dispose(); exit 0 }   # for TestScriptGivesUpTests

try {
    $b = Invoke-Step 'build' { dotnet build "$repo/Darg.sln" -v quiet -nologo -nodeReuse:false }   # WOR-0210: no MSBuild workers left behind
    if (-not $Full) {
        $errs = @($b | Where-Object { $_ -match ': error ' } | ForEach-Object { $_.Trim() } | Select-Object -Unique)
        $warns = @($b | Where-Object { $_ -match ': warning ' } | ForEach-Object { $_.Trim() } | Select-Object -Unique).Count
        $errs | Select-Object -First 30 | ForEach-Object { Write-Host $_ -ForegroundColor Red }
        if ($errs.Count -gt 30) { Write-Host "... and $($errs.Count - 30) more errors, in the log" }
        if (-not $errs.Count -and $stepExit -ne 0) { Show-Tail $b }
        Write-Host "Build: $($errs.Count) errors, $warns warnings"
    }
    if ($stepExit -ne 0) { Write-Host "BUILD FAILED" -ForegroundColor Red; exit 1 }

    # WOR-0479, WOR-0485: the banned-API and static-hook baselines (src/.editorconfig) may only go down; a count that differs fails the run
    if (-not $env:DARG_TEST_SKIP_BANNED) {
        $o = Invoke-Step 'banned-baseline' { & pwsh -NoProfile -File "$repo/tools/banned-baseline.ps1" -Check }
        if ($stepExit -ne 0) { if (-not $Full) { Show-Tail $o 25 }; Write-Host "BANNED-API BASELINE CHANGED (docs/csharp-standards.md)" -ForegroundColor Red; exit 1 }
    }

    # WOR-0487: the analyzer rule list and the .editorconfig's rules-off block must agree (cheap: no build)
    $o = Invoke-Step 'analyzer-rules' { & pwsh -NoProfile -File "$repo/tools/analyzer-rules.ps1" -Check }
    if ($stepExit -ne 0) { if (-not $Full) { Show-Tail $o 25 }; Write-Host "ANALYZER RULES DISAGREE (src/analyzer-rules.tsv, .editorconfig)" -ForegroundColor Red; exit 1 }

    $results = Join-Path $shots 'test-results'
    if (Test-Path -LiteralPath $results) { Remove-Item -LiteralPath $results -Recurse -Force }
    $failed = @(); $ran = @{}
    function Invoke-Suite([string]$name, [string]$project) {
        Write-Host "`n== $name ==" -ForegroundColor Cyan
        $a = @('test', "$repo/tests/$project", '--no-build', '-nologo', '--results-directory', $results, '--logger', "trx;LogFileName=$name.trx")
        if ($Filter) { $a += @('--filter', "FullyQualifiedName~$Filter") } elseif ($areaFilter) { $a += @('--filter', $areaFilter) }
        $o = Invoke-Step $name { & dotnet @a }
        if ($stepExit -ne 0) { $script:failed += $name }
        if (-not $Full -and -not (Show-Trx $name (Join-Path $results "$name.trx"))) { Show-Tail $o }
        # how many tests ran, from the trx (none is written when the filter matched nothing)
        $trx = Join-Path $results "$name.trx"
        $script:ran[$name] = if (Test-Path -LiteralPath $trx) { [int]([xml](Get-Content -LiteralPath $trx -Raw)).TestRun.ResultSummary.Counters.total } else { 0 }
    }
    # The whole integration suite runs as DARG_TEST_SHARDS processes at once (default 3, WOR-0356; 2 from WOR-0226): its tests run one
    # after another within a process (one app, one DARG_HOME), so two processes, each with its own share of the test
    # classes and its own sandbox folder (Sandbox.RunFolder), take about half the time. The classes are shared out by
    # how long each took last time, else by how many tests each has; the last shard runs every test not in the others,
    # so a class the split didn't see still runs. The times are kept for the machine (integration-times.json in
    # %LOCALAPPDATA%\Darg, merged after every sharded run in any worktree; WOR-0356), since an agent's worktree is new
    # and had none: split by test count, one run's shards took 27 and 58 minutes.
    function Invoke-Shards([string]$project, [int]$count) {
        Write-Host "`n== integration ($count processes) ==" -ForegroundColor Cyan
        $timesFile = Join-Path $env:LOCALAPPDATA 'Darg\integration-times.json'
        $times = @{}
        foreach ($f in @((Join-Path $shots 'integration-times.json'), $timesFile)) {   # the machine's last, so it wins
            if (Test-Path -LiteralPath $f) { try { (Get-Content -LiteralPath $f -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $times[$_.Name] = [double]$_.Value } } catch { } }
        }
        $classes = @{}
        foreach ($f in Get-ChildItem -LiteralPath "$repo/tests/$project" -Filter *.cs) {
            $text = Get-Content -LiteralPath $f.FullName -Raw
            $tests = ([regex]::Matches($text, '\[Avalonia(Fact|Theory)|\[InlineData')).Count
            if ($tests -eq 0) { continue }
            foreach ($m in [regex]::Matches($text, '(?m)^\s*public\s+(?:sealed\s+|static\s+)*class\s+(\w+)')) { $classes[$m.Groups[1].Value] = $tests }
        }
        $loads = @(0.0) * $count; $parts = @(); for ($i = 0; $i -lt $count; $i++) { $parts += , [System.Collections.Generic.List[string]]::new() }
        $order = $classes.Keys | Sort-Object { if ($times.ContainsKey($_)) { $times[$_] } else { 2.5 * $classes[$_] } } -Descending
        foreach ($c in $order) {
            $w = if ($times.ContainsKey($c)) { $times[$c] } else { 2.5 * $classes[$c] }
            $i = [array]::IndexOf($loads, ($loads | Measure-Object -Minimum).Minimum)
            $parts[$i].Add($c); $loads[$i] += $w
        }
        $named = @(); for ($i = 0; $i -lt $count - 1; $i++) { $named += $parts[$i] }
        for ($i = 0; $i -lt $count; $i++) { Write-Host ("shard {0}: {1} classes, about {2:N0} s" -f ($i + 1), $parts[$i].Count, $loads[$i]) }
        Write-Host "Each shard's output shows when it has finished."
        $runs = @()
        for ($i = 0; $i -lt $count; $i++) {
            $n = $i + 1
            $filter = if ($i -lt $count - 1) { ($parts[$i] | ForEach-Object { "FullyQualifiedName~.$_." }) -join '|' }
                      elseif ($named.Count) { ($named | ForEach-Object { "FullyQualifiedName!~.$_." }) -join '&' }
                      else { 'FullyQualifiedName~.' }
            $a = @('test', "`"$repo/tests/$project`"", '--no-build', '-nologo', '--results-directory', "`"$results`"",
                '--logger', "`"trx;LogFileName=integration-$n.trx`"", '--filter', "`"$filter`"")
            $env:DARG_TEST_SHARD = "$n"
            $out = Join-Path $results "integration-$n.out"
            New-Item -ItemType Directory -Force $results | Out-Null
            $runs += [pscustomobject]@{ N = $n; Out = $out; P = (Start-Process dotnet -ArgumentList $a -NoNewWindow -PassThru -RedirectStandardOutput $out -RedirectStandardError "$out.err") }
            Remove-Item Env:DARG_TEST_SHARD
        }
        $total = 0; $newTimes = @{}
        foreach ($r in $runs) {
            $r.P.WaitForExit()
            Write-Host "`n-- integration shard $($r.N) of $count --" -ForegroundColor Cyan
            $o = @(Get-Content -LiteralPath $r.Out, "$($r.Out).err" -ErrorAction SilentlyContinue | Where-Object { $_.Trim() })
            Add-Content -LiteralPath $logPath -Value (@("`n===== integration shard $($r.N) =====") + $o)
            if ($Full) { $o | Write-Host }
            if ($r.P.ExitCode -ne 0) { $script:failed += "integration shard $($r.N)" }
            $trx = Join-Path $results "integration-$($r.N).trx"
            if (-not $Full -and -not (Show-Trx "shard $($r.N)" $trx)) { Show-Tail $o }
            if (-not (Test-Path -LiteralPath $trx)) { continue }
            $x = [xml](Get-Content -LiteralPath $trx -Raw)
            $total += [int]$x.TestRun.ResultSummary.Counters.total
            foreach ($t in $x.TestRun.Results.UnitTestResult) {
                $c = ($t.testName -split '\(')[0] -replace '\.[^.]+$', '' -replace '^.*\.', ''
                $newTimes[$c] = [double]$newTimes[$c] + [TimeSpan]::Parse($t.duration).TotalSeconds
            }
        }
        $script:ran['integration'] = $total
        if ($newTimes.Count) {
            # merged into what the machine knew (a class this run didn't have keeps its time), through a temp file so a
            # run reading it meanwhile never sees half of it
            # Under a lock, and read again inside it (WOR-0474): twelve runs ending in the same minute each merged into the file
            # they had read when they started, and the last to move its temp file in dropped everyone else's classes.
            $tl = $null; $tu = (Get-Date).AddSeconds(30)
            while (-not $tl -and (Get-Date) -lt $tu) {
                try { $tl = [IO.File]::Open("$timesFile.lock", 'OpenOrCreate', 'ReadWrite', 'None') } catch [IO.IOException] { Start-Sleep -Milliseconds (50 + (Get-Random -Maximum 100)) }
            }
            try {
                if (Test-Path -LiteralPath $timesFile) { try { (Get-Content -LiteralPath $timesFile -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $times[$_.Name] = [double]$_.Value } } catch { } }
                foreach ($k in $newTimes.Keys) { $times[$k] = $newTimes[$k] }
                $sorted = [ordered]@{}; foreach ($k in ($times.Keys | Sort-Object)) { $sorted[$k] = [math]::Round($times[$k], 1) }
                $temp = "$timesFile.$PID.tmp"
                $sorted | ConvertTo-Json | Set-Content -LiteralPath $temp -Encoding utf8
                try { Move-Item -LiteralPath $temp -Destination $timesFile -Force } catch { Remove-Item -LiteralPath $temp -ErrorAction SilentlyContinue }
            } finally { if ($tl) { $tl.Dispose() } }
        }
    }

    if ($both -or $Unit) { Invoke-Suite 'unit' 'Darg.Core.Tests' }
    if ($both -or $Integration) {
        Wait-Load   # the build and unit tests took minutes, in which other runs started
        # Fewer processes each as more runs go at once (WOR-0474): three shards is for a machine with one other suite; with
        # five others going, three each is 18 test hosts on a hard disk that two suites already saturate. DARG_TEST_SHARDS wins.
        $peers = Get-Peers
        $shards = if ($env:DARG_TEST_SHARDS -as [int]) { [math]::Max(1, [int]$env:DARG_TEST_SHARDS) } elseif ($peers -le 1) { 3 } elseif ($peers -le 4) { 2 } else { 1 }
        if (-not $env:DARG_TEST_SHARDS) { Write-Host "$peers other test runs going; $shards integration process(es)." }
        # WOR-0474: the tests' waits (DargApp.Wait) are 30 s of a machine to themselves; with other runs going the drive is
        # what they wait on, and twelve suites made 37 tests time out that passed alone. So each wait is stretched by one
        # for every two other runs (cap 8), unless DARG_TEST_WAIT_SCALE says otherwise (1 for none).
        if (-not $env:DARG_TEST_WAIT_SCALE) { $env:DARG_TEST_WAIT_SCALE = [string](1 + [math]::Min(7, [math]::Floor($peers / 2))); if ($peers -gt 1) { Write-Host "Test waits stretched x$($env:DARG_TEST_WAIT_SCALE) (DARG_TEST_WAIT_SCALE)." } }
# And the sandboxes leave the hard disk: with another run going they go under %LOCALAPPDATA%\Darg\test-sandboxes (the system
# drive, an SSD here; DARG_TEST_ROOT names another place, "none" keeps them in .shots), a folder per repo folder inside.
if (-not $env:DARG_TEST_ROOT -and $peers -ge 1) { $env:DARG_TEST_ROOT = Join-Path $env:LOCALAPPDATA 'Darg\test-sandboxes'; Write-Host "Integration sandboxes on $env:DARG_TEST_ROOT (DARG_TEST_ROOT)." }
if ($env:DARG_TEST_ROOT -eq 'none') { Remove-Item Env:DARG_TEST_ROOT }
        if ($Filter -or $areaFilter -or $shards -eq 1) { Invoke-Suite 'integration' 'Darg.Desktop.Tests' } else { Invoke-Shards 'Darg.Desktop.Tests' $shards }
        Write-Host "Integration folders and pictures: $(if ($env:DARG_TEST_ROOT) { $env:DARG_TEST_ROOT } else { "$repo/.shots/integration" })"
    }

    # No tests run is not a pass: a mistyped -Filter, or a suite that found nothing to run.
    $total = ($ran.Values | Measure-Object -Sum).Sum
    if (($Filter -or $areaFilter) -and $total -eq 0) {
        Write-Host "`nNo test matches '$(if ($Filter) { "-Filter $Filter" } else { "the areas $($sel.Areas -join ', ')" })' (-Filter matches against Namespace.Class.Method, e.g. Send_back)." -ForegroundColor Red
        exit 1
    }
    if (-not $Filter -and -not $areaFilter) { foreach ($k in $ran.Keys) { if ($ran[$k] -eq 0 -and $failed -notcontains $k) { $failed += "$k (no tests ran)" } } }

    $counts = ($ran.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Name) $($_.Value)" }) -join ', '
    if ($failed.Count) { Write-Host "`nFAILED: $($failed -join ', ') (tests run: $counts)" -ForegroundColor Red; exit 1 }
    Write-Host "`nAll passed ($counts tests)." -ForegroundColor Green
}
finally { if ($slot) { $slot.Dispose() }; $lock.Dispose() }
