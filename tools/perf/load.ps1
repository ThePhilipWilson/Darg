# Load-test Darg (WOR-0076): launch the debug build on a throwaway instance (.shots/perf-home, a copy of a board),
# start agents on N cards at once through the API's work-on (the same path as ▶ Work on N), and print stalls.log:
# every gap over -StallMs in the UI thread's heartbeat, with what ran in it. The agents are fake_claude.py, which
# streams tool calls at -Rate a second for -Seconds (-Touch: rewriting its card every FAKE_TOUCH_EVERY s); -Real
# uses the real claude (it costs sessions). -Switch then flips sections and agents, -Scroll scrolls the open
# transcript through UI Automation; -Rounds repeats the agent switches. -Transcripts n starts no work: it saves
# -Cards chat agents of n entries each (as the fake's steps: a text and a Read with a -Result-sized result) to switch
# between (WOR-0230: pwsh -File tools/perf/load.ps1 -Cards 4 -Transcripts 500 -Switch -Rounds 3 -Section Agents -Wait 0).
# Toasts show for real when the fake turns end. Build first: dotnet build.
#   pwsh -File tools/perf/load.ps1 -Cards 5 -Section Board -Touch -StallMs 100
# -Qa (WOR-0362): the first -Cards cards are put in the QA Ready column and the run presses QA Run All (the API's qa-all)
# instead of Work on, so ten QA stages start together.
# It prints the machine's load before and after (commit, busiest disk, claude processes); -Quiet waits up to -QuietWait
# minutes for commit under 80% and no disk over 50% busy first (WOR-0362: tune SpreadPerFrame / FramePause only from those).
param([string]$Board = "$(Split-Path (git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir))/.darg/tasks", # the main checkout's, from a worktree too
      [int]$Cards = 5, [int]$Wait = 40, [string]$Section = 'Board', [switch]$Real, [switch]$Keep,
      [double]$Rate = 5, [int]$Seconds = 30, [int]$Result = 4000, [switch]$Touch, [switch]$Switch, [switch]$Scroll, [int]$StallMs = 200, [int]$Rounds = 1,
      [int]$Transcripts = 0, [switch]$Qa, [switch]$Quiet, [int]$QuietWait = 30, [int]$StartWait = 120)
$ErrorActionPreference = 'Stop'
# the machine's load, recorded with every run (WOR-0362): WOR-0318's runs swung 202 to 714 ms on one build with commit at 90%+
# and D: 100% busy, so a stall number means nothing without it. Commit is committed over the limit; disk is the busiest
# physical disk's busy time (100 - idle), averaged over three one-second samples.
function MachineLoad {
    $commit = (Get-CimInstance Win32_PerfFormattedData_PerfOS_Memory).PercentCommittedBytesInUse
    $busy = @{}
    for ($s = 0; $s -lt 3; $s++) {
        foreach ($d in Get-CimInstance Win32_PerfFormattedData_PerfDisk_PhysicalDisk -Filter "Name <> '_Total'") {
            $busy[$d.Name] = [double]$busy[$d.Name] + (100 - [double]$d.PercentIdleTime) / 3
        }
        if ($s -lt 2) { Start-Sleep -Seconds 1 }
    }
    $top = $busy.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 1
    $claudes = @(Get-Process claude -ErrorAction SilentlyContinue).Count
    [pscustomobject]@{ Commit = [int]$commit; Disk = [int][math]::Round($top.Value); DiskName = $top.Name; Claudes = $claudes
        Quiet = ($commit -lt 80 -and $top.Value -lt 50)
        Text = "commit $commit%, disk $([math]::Round($top.Value))% busy ($($top.Name)), $claudes claude processes" }
}
# -Quiet: wait up to -QuietWait minutes for a quiet machine (commit under 80%, no disk over 50% busy), else stop
$load = MachineLoad
if ($Quiet -and -not $load.Quiet) {
    $until = (Get-Date).AddMinutes($QuietWait)
    while (-not $load.Quiet -and (Get-Date) -lt $until) {
        "$(Get-Date -Format HH:mm:ss) waiting for a quiet machine: $($load.Text)"
        Start-Sleep -Seconds 30
        $load = MachineLoad
    }
    if (-not $load.Quiet) { throw "the machine didn't go quiet in $QuietWait minutes: $($load.Text)" }
}
"machine before: $($load.Text)$(if ($load.Quiet) { ' (quiet)' } else { ' (NOT quiet)' })"
$here = $PSScriptRoot
$wt = (Resolve-Path "$here/../..").Path
$exe = "$wt/src/Darg.Desktop/bin/Debug/net10.0-windows10.0.19041.0/Darg.Desktop.exe"
$home2 = "$wt/.shots/perf-home"
New-Item -ItemType Directory -Force "$home2/proj/repo" | Out-Null
if (-not (Test-Path "$home2/proj/repo/.git")) { git -C "$home2/proj/repo" init -q }
$r = $home2.Replace('\', '/')
@"
{ "name": "perf", "projects": [ { "id": "perf", "name": "Perf", "color": "#e07ab8",
  "boards": "$r/proj/tasks", "repos": [ "$r/proj/repo" ], "features": [] } ] }
"@ | Set-Content -LiteralPath "$home2/instance.json" -Encoding utf8
# the memory hold (WOR-0294) off in this throwaway instance: with the machine's commit over its threshold every agent waited
# as Pending and started no claude, so the run measured no starts at all
New-Item -ItemType Directory -Force "$home2/synced" | Out-Null
$settingsFile = "$home2/synced/settings.json"
$settings = if (Test-Path -LiteralPath $settingsFile) { Get-Content -Raw -LiteralPath $settingsFile | ConvertFrom-Json -AsHashtable } else { @{} }
if ($null -eq $settings) { $settings = @{} }
$settings['memoryHoldPercent'] = 0
$settings | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $settingsFile -Encoding utf8
Set-Content -LiteralPath "$home2/claude.cmd" -Value "@python `"$here/fake_claude.py`" %*" -Encoding ascii
Remove-Item -Force -ErrorAction SilentlyContinue "$home2/stalls.log", "$home2/crash.log"
# saved agents live in the repo's .darg since AGE-0003: one a killed run cut off comes back live on its card, and the next
# run's work-on refuses that card ("None of those cards…"), so they go too, with the list of what was running
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue "$home2/agents", "$home2/proj/tasks", "$home2/proj/repo/.darg/agents",
    "$home2/proj/repo/.darg/chats", "$home2/running-agents.json", "$home2/was-running.json"
# a fresh copy of the board each run, so the same cards are free to start
Copy-Item -Recurse -Force -LiteralPath $Board -Destination "$home2/proj/tasks"
$seeded = @()
if ($Transcripts -gt 0) {
    New-Item -ItemType Directory -Force "$home2/agents/perf" | Out-Null
    $big = "x" * $Result
    for ($a = 0; $a -lt $Cards; $a++) {
        $id = '{0:x10}' -f (0xa0000 + $a)
        $items = [Collections.Generic.List[object]]::new()
        $items.Add(@{ kind = "user"; text = "Long chat ${a}: keep going" })
        for ($n = 0; $items.Count -lt $Transcripts; $n++) {
            $items.Add(@{ kind = "text"; text = "Step ${n}: " + ("looking at the code " * 15) })
            $items.Add(@{ kind = "tool"; name = "Read"; summary = "src/file$n.cs"; result = $big })
        }
        $t = (Get-Date).AddMinutes(-30 + $a).ToString("o")
        @{ id = $id; name = "Long chat $a"; cwd = "$r/proj/repo"; project = "perf"; purpose = "chat"; sessionId = "session-$id"
           created = $t; updated = $t; items = $items } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$home2/agents/perf/$id.json" -Encoding utf8
        $seeded += $id
    }
}
$main = (Get-ChildItem "$home2/proj/tasks" -Directory | Select-Object -First 1).FullName
# the cards it starts are reopened in this copy (WOR-0358): once the first board's first cards were all done, work-on refused
# every one ("None of those cards…") and the run measured no starts
if (-not $seeded) {
    Get-ChildItem "$main/items" -Filter *.md | Sort-Object { ($_.BaseName -split ' - ')[0] } | Select-Object -First $Cards | ForEach-Object {
        $text = [IO.File]::ReadAllText($_.FullName) -replace '(?m)^- \*\*Status:\*\* .*$', ('- **Status:** ' + $(if ($Qa) { 'QA Ready' } else { 'Backlog' }))
        [IO.File]::WriteAllText($_.FullName, $text)
    }
}
$env:DARG_HOME = $home2
$env:DARG_SECTION = $Section
$env:DARG_STALL_MS = "$StallMs"
if (-not $Real) { $env:CLAUDE_PATH = "$home2/claude.cmd" } else { Remove-Item Env:\CLAUDE_PATH -ErrorAction SilentlyContinue }
$env:FAKE_RATE = "$Rate"; $env:FAKE_SECONDS = "$Seconds"; $env:FAKE_RESULT = "$Result"; $env:FAKE_TOUCH = $(if ($Touch) { '1' } else { '0' })
$p = Start-Process -FilePath $exe -WindowStyle Normal -PassThru
try {
    $token = $null; $port = $null
    # -StartWait seconds for its API: on a loaded machine (WOR-0318: commit 85%, D: 100% busy) it took over the old 30 s
    for ($i = 0; $i -lt $StartWait * 2 -and -not $port; $i++) {
        Start-Sleep -Milliseconds 500
        $token = (Get-Content -Raw -ErrorAction SilentlyContinue "$home2/artifact-token")
        # HttpListener's socket belongs to http.sys: find the URL registered in this process's request queue
        $pids = @(); $mine = $false
        foreach ($line in (netsh http show servicestate view=requestq)) {
            if ($line -match '^Request queue name:') { $mine = $false; continue }
            if ($line -match '^\s+ID: (\d+),') { if ([int]$Matches[1] -eq $p.Id) { $mine = $true }; continue }
            if ($mine -and $line -match 'LOCALHOST:(\d+)/') { $port = [int]$Matches[1]; break }
        }
    }
    if (-not $port) { throw "no API port in $StartWait s" }
    $token = $token.Trim()
    Start-Sleep -Seconds 4  # let it settle: startup stalls aren't what's measured

    if (-not $seeded) {
    # the first cards by id (on the Workbench board, done ones: start visible ones by hand with the API to watch them)
    $ids = @(Get-ChildItem "$main/items" -Filter *.md | ForEach-Object { ($_.BaseName -split ' - ')[0] } | Sort-Object | Select-Object -First $Cards)
    "starting $($ids -join ' ') on port $port at $(Get-Date -Format HH:mm:ss.fff)"
    $sw = [Diagnostics.Stopwatch]::StartNew()
    if ($Qa) {
        $r = Invoke-RestMethod -Method Post -Uri "http://localhost:$port/api/$token/qa-all" -ContentType 'application/json' -Body (@{ project = 'perf' } | ConvertTo-Json)
        "qa-all returned in $($sw.ElapsedMilliseconds) ms: $r"
    } else {
    $r = Invoke-RestMethod -Method Post -Uri "http://localhost:$port/api/$token/work-on" -ContentType 'application/json' `
        -Body (@{ project = 'perf'; cards = ($ids -join ' '); force = $true } | ConvertTo-Json) # reopened, they block each other
    "work-on returned in $($sw.ElapsedMilliseconds) ms: $r"
    }
    }
    Start-Sleep -Seconds $Wait
    if ($Switch) {
        function Api($name, $body) {
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $r = Invoke-RestMethod -Method Post -Uri "http://localhost:$port/api/$token/$name" -ContentType 'application/json' -Body ($body | ConvertTo-Json)
            "$(Get-Date -Format HH:mm:ss.fff) $name $($body | ConvertTo-Json -Compress) $($sw.ElapsedMilliseconds) ms"
            Start-Sleep -Milliseconds 1500
        }
        $list = (Invoke-WebRequest -Method Post -Uri "http://localhost:$port/api/$token/agents" -ContentType 'application/json' -Body '{"project":"perf"}').Content
        $agentIds = if ($seeded) { $seeded } else { @($list | Select-String -AllMatches '"id":\s*"([0-9a-f]{10})"' | ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value }) }
        foreach ($s in 'Board', 'Home', 'Agents', 'Board', 'Notes', 'Agents') { Api 'show' @{ project = 'perf'; section = $s } }
        # -Rounds: show each agent that many times over (WOR-0230 measured 4 agents x 3 = 12 switches)
        for ($round = 0; $round -lt $Rounds; $round++) { foreach ($a in $agentIds) { Api 'show' @{ project = 'perf'; agent = $a } } }
    }
    if ($Scroll) {
        # scroll the open transcript top to bottom through UI Automation (the scroll viewer with the most to scroll)
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
        $root = [Windows.Automation.AutomationElement]::RootElement.FindFirst([Windows.Automation.TreeScope]::Children,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id))
        $cond = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsScrollPatternAvailableProperty, $true)
        $best = $null; $size = 101
        foreach ($e in $root.FindAll([Windows.Automation.TreeScope]::Descendants, $cond)) {
            $sp = $e.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
            if ($sp.Current.VerticallyScrollable -and $sp.Current.VerticalViewSize -lt $size) { $best = $sp; $size = $sp.Current.VerticalViewSize }
        }
        if ($best) {
            "$(Get-Date -Format HH:mm:ss.fff) scrolling a view showing $([math]::Round($size,1))% of its height"
            foreach ($pct in (100, 95, 90, 85, 80, 75, 70, 65, 60, 55, 50, 45, 40, 35, 30, 25, 20, 15, 10, 5, 0)) {
                $best.SetScrollPercent(-1, $pct); Start-Sleep -Milliseconds 60
            }
            "$(Get-Date -Format HH:mm:ss.fff) scrolled"
        } else { "no scrollable view found" }
    }
}
finally {
    if (-not $Keep) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
}
$after = MachineLoad
"machine after: $($after.Text)$(if ($after.Quiet) { ' (quiet)' } else { ' (NOT quiet)' })"
"--- stalls.log"
Get-Content -ErrorAction SilentlyContinue "$home2/stalls.log"
if (Test-Path "$home2/crash.log") { "--- crash.log"; Get-Content "$home2/crash.log" | Select-Object -First 30 }
