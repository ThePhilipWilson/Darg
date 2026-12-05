# How Darg scales with the number of agents at once (WOR-0315). For each count it starts the debug build on a
# throwaway instance (.shots/scale-home, a copy of the board), starts that many card agents at once through the API's
# work-on (as ▶ Work on N does), and samples every second until their turns end: Darg's own private bytes, working set,
# handles, threads and CPU; every process under Darg (the agents and what they started) and their private bytes; the
# agents' states from the API; and afterwards the UI thread's stalls (stalls.log) over the run. The agents are
# fake_claude.py (a python process each, ~15 MB; Fettle's spare session is one more, in the 0 row too), so this measures what Darg does per agent, not what Claude Code
# costs: that is tools/perf/agent-cost.ps1's (real sessions, ~500 MB each).
# -GitWorktrees n also times n `git worktree add` run at once on one repo, as n card agents starting together do.
#   pwsh -NoProfile -File tools/perf/scale.ps1                               # 1, 5, 10, 20, 40 agents, 1 tool call/s each
#   pwsh -NoProfile -File tools/perf/scale.ps1 -Counts 40 -Rate 5 -Touch      # a heavier stream, agents rewriting their cards
#   pwsh -NoProfile -File tools/perf/scale.ps1 -Counts none -GitWorktrees 40  # only the git part
# Build first (dotnet build). Writes .shots/scale/<time>.json beside the table. The findings: docs/agent-cost.md.
param([string[]]$Counts = @('1', '5', '10', '20', '40'),
      [double]$Rate = 1, [int]$Seconds = 60, [switch]$Touch, [string]$Section = 'Board', [int]$StallMs = 100,
      [int]$Settle = 8, [int]$After = 15, [int]$GitWorktrees = 0,
      [string]$Board = "$(Split-Path (git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir))/.darg/tasks")
$ErrorActionPreference = 'Stop'
$Counts = @($Counts -split ',' | Where-Object { $_ -and $_ -ne 'none' } | ForEach-Object { [int]$_ } | Where-Object { $_ -ge 0 })   # 0: Darg with no agents, 40 s, the baseline
$here = $PSScriptRoot
$wt = (Resolve-Path "$here/../..").Path
$exe = "$wt/src/Darg.Desktop/bin/Debug/net10.0-windows10.0.19041.0/Darg.Desktop.exe"
$out = Join-Path $wt '.shots/scale'
New-Item -ItemType Directory -Force $out | Out-Null

Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class ScaleSnap {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PE { public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint f, uint p);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr h, ref PE e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr h, ref PE e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    // every process below root: pid -> exe name
    public static Dictionary<int, string> Under(int root) {
        var all = new Dictionary<int, Tuple<int, string>>();
        var h = CreateToolhelp32Snapshot(2, 0);
        var e = new PE { dwSize = (uint)Marshal.SizeOf(typeof(PE)) };
        if (Process32FirstW(h, ref e)) do { all[(int)e.th32ProcessID] = Tuple.Create((int)e.th32ParentProcessID, e.szExeFile); } while (Process32NextW(h, ref e));
        CloseHandle(h);
        var d = new Dictionary<int, string>(); var grew = true; var set = new HashSet<int> { root };
        while (grew) { grew = false; foreach (var kv in all) if (set.Contains(kv.Value.Item1) && kv.Key != root && set.Add(kv.Key)) { d[kv.Key] = kv.Value.Item2; grew = true; } }
        return d;
    }
}
'@

function Commit { $os = Get-CimInstance Win32_OperatingSystem; [math]::Round(($os.TotalVirtualMemorySize - $os.FreeVirtualMemory) / 1MB, 1) }

function Run([int]$n) {
    $home2 = "$wt/.shots/scale-home"
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $home2
    New-Item -ItemType Directory -Force "$home2/proj/repo", "$home2/synced" | Out-Null
    git -C "$home2/proj/repo" init -q
    $r = $home2.Replace('\', '/')
    @"
{ "name": "scale", "projects": [ { "id": "perf", "name": "Perf", "color": "#e07ab8",
  "boards": "$r/proj/tasks", "repos": [ "$r/proj/repo" ], "features": [] } ] }
"@ | Set-Content -LiteralPath "$home2/instance.json" -Encoding utf8
    # the memory hold off (WOR-0294): this measures Darg's work per agent, and other agents' builds on this machine
    # would otherwise hold some of ours as Pending part way through
    '{ "memoryHoldPercent": 0 }' | Set-Content -LiteralPath "$home2/synced/settings.json" -Encoding utf8
    Set-Content -LiteralPath "$home2/claude.cmd" -Value "@python `"$here/fake_claude.py`" %*" -Encoding ascii
    Copy-Item -Recurse -Force -LiteralPath $Board -Destination "$home2/proj/tasks"
    $main = (Get-ChildItem "$home2/proj/tasks" -Directory | Sort-Object { $_.Name -ne 'Main' } | Select-Object -First 1).FullName
    # the copy keeps every real card (so board reads cost what they do), and gets n new open ones in the backlog to work
    # on: the real board's oldest cards are done, and work-on refuses a card in Done
    $prefix = (Get-Content -Raw "$main/board.json" | ConvertFrom-Json).prefix
    # work-on finds cards on the boards showing, and with no pick the first board shows, so show the one they're on
    New-Item -ItemType Directory -Force "$home2/proj/repo/.darg" | Out-Null
    Split-Path -Leaf $main | Set-Content -LiteralPath "$home2/proj/repo/.darg/shown-boards" -Encoding utf8
    $ids = @(1..$n | Where-Object { $_ -gt 0 } | ForEach-Object {
        $id = '{0}-{1:0000}' -f $prefix, (9000 + $_)
        @"
# ${id}: Scale test card $_

- **Status:** Backlog
- **Priority:**
- **Type:** Task
- **Labels:** scale
- **Created:** 2026-12-05

## Description

A card for tools/perf/scale.ps1 to start an agent on.
"@ | Set-Content -LiteralPath "$main/items/$id - Scale test card $_.md" -Encoding utf8
        $id })

    $env:DARG_HOME = $home2; $env:DARG_SECTION = $Section; $env:DARG_STALL_MS = "$StallMs"; $env:DARG_PERF_SECONDS = '5'
    $env:CLAUDE_PATH = "$home2/claude.cmd"
    $env:FAKE_RATE = "$Rate"; $env:FAKE_SECONDS = "$Seconds"; $env:FAKE_RESULT = '4000'
    $env:FAKE_TOUCH = $(if ($Touch) { '1' } else { '0' })
    $commit0 = Commit
    $p = Start-Process -FilePath $exe -WindowStyle Normal -PassThru
    try {
        $port = $null
        for ($i = 0; $i -lt 60 -and -not $port; $i++) {
            Start-Sleep -Milliseconds 500
            $mine = $false
            foreach ($line in (netsh http show servicestate view=requestq)) {
                if ($line -match '^Request queue name:') { $mine = $false; continue }
                if ($line -match '^\s+ID: (\d+),') { if ([int]$Matches[1] -eq $p.Id) { $mine = $true }; continue }
                if ($mine -and $line -match 'LOCALHOST:(\d+)/') { $port = [int]$Matches[1]; break }
            }
        }
        if (-not $port) { throw "no API port" }
        $token = (Get-Content -Raw "$home2/artifact-token").Trim()
        $api = "http://localhost:$port/api/$token"
        Start-Sleep -Seconds $Settle   # start-up stalls aren't what's measured
        $p.Refresh()
        $base = [pscustomobject]@{ Priv = $p.PrivateMemorySize64; Ws = $p.WorkingSet64; Handles = $p.HandleCount; Threads = $p.Threads.Count; Cpu = $p.TotalProcessorTime.TotalSeconds }
        $from = Get-Date
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $said = if ($n -gt 0) { Invoke-RestMethod -Method Post -Uri "$api/work-on" -ContentType 'application/json' -Body (@{ project = 'perf'; cards = ($ids -join ' '); force = 'true' } | ConvertTo-Json) }
        $workOnMs = $sw.ElapsedMilliseconds
        if ($n -gt 0) { Write-Host "work-on ($workOnMs ms): $said" }
        $samples = [System.Collections.Generic.List[object]]::new()
        $allWorking = $null; $allDone = $null; $apiMs = [System.Collections.Generic.List[double]]::new()
        $limit = $(if ($n -gt 0) { $Seconds + 90 } else { 40 })
        while ($sw.Elapsed.TotalSeconds -lt $limit) {
            Start-Sleep -Milliseconds 1000
            $p.Refresh()
            $kids = [ScaleSnap]::Under($p.Id)
            $kidPriv = 0L
            foreach ($id in $kids.Keys) { try { $kidPriv += [System.Diagnostics.Process]::GetProcessById($id).PrivateMemorySize64 } catch {} }
            $s = [pscustomobject]@{ T = [math]::Round($sw.Elapsed.TotalSeconds, 1); Priv = $p.PrivateMemorySize64; Ws = $p.WorkingSet64; Handles = $p.HandleCount
                Threads = $p.Threads.Count; Cpu = $p.TotalProcessorTime.TotalSeconds; Kids = $kids.Count; KidPriv = $kidPriv
                Python = @($kids.Values | Where-Object { $_ -eq 'python.exe' }).Count; States = '' }
            # the agents' states every 3 s (the API answers on the UI thread, so it is itself a probe of how held it is)
            if ([int]$s.T % 3 -eq 0) {
                $t0 = [Diagnostics.Stopwatch]::StartNew()
                try {
                    $list = Invoke-RestMethod -Method Post -Uri "$api/agents" -ContentType 'application/json' -Body '{"project":"perf"}' -TimeoutSec 30
                    $apiMs.Add($t0.Elapsed.TotalMilliseconds)
                    if ($list -is [string]) { $list = $list | ConvertFrom-Json }
                    $agents = @($list | ForEach-Object { $_ }) | Where-Object { $_.id }
                    $s.States = ($agents | Group-Object state | ForEach-Object { "$($_.Count) $($_.Name)" }) -join ', '
                    $working = @($agents | Where-Object { $_.state -in 'working', 'starting' }).Count
                    if ($n -gt 0 -and -not $allWorking -and @($agents | Where-Object state -eq 'working').Count -ge $n) { $allWorking = $s.T }
                    if ($allWorking -and $working -eq 0 -and -not $allDone) { $allDone = $s.T }
                } catch { $s.States = "api: $($_.Exception.Message)" }
            }
            $samples.Add($s)
            if ($allDone -and $s.T -ge $allDone + $After) { break }
        }
        $p.Refresh()
        $cpu = $p.TotalProcessorTime.TotalSeconds - $base.Cpu
        $span = $sw.Elapsed.TotalSeconds
    } finally {
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
        # whatever an agent left (none should be: Darg's job ends them with it)
        Get-CimInstance Win32_Process -Filter "Name='python.exe'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($here) -and $_.CommandLine -match 'fake_claude' } |
            ForEach-Object { try { Stop-Process -Id $_.ProcessId -Force -ErrorAction Stop } catch {} }
    }
    # the stalls over the run, from the work-on on
    $stalls = @(Get-Content -ErrorAction SilentlyContinue "$home2/stalls.log" | Where-Object { $_ -match '^(\S+ \S+) stall (\d+) ms' -and [datetime]$Matches[1] -ge $from } |
        ForEach-Object { $null = $_ -match '^(\S+ \S+) stall (\d+) ms(?:: (.*?))? · '; [pscustomobject]@{ Ms = [int]$Matches[2]; What = $Matches[3] } })
    $sec = @{}
    foreach ($st in $stalls) { if ($st.What) { foreach ($part in ($st.What -split ', (?=[A-Za-z])')) { if ($part -match '^(.*?) (\d+)(?: \(x\d+\))?$' -and $Matches[1] -notmatch ' > ') { $sec[$Matches[1]] += [int]$Matches[2] } } } }
    $top = ($sec.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 4 | ForEach-Object { "$($_.Key) $($_.Value)" }) -join ', '
    $peak = { param($k) ($samples | Measure-Object $k -Maximum).Maximum }
    Copy-Item -Force -ErrorAction SilentlyContinue "$home2/stalls.log" "$out/stalls-$n.log"
    Copy-Item -Force -ErrorAction SilentlyContinue "$home2/perf.log" "$out/perf-$n.log"
    Copy-Item -Force -ErrorAction SilentlyContinue "$home2/agents.log" "$out/agents-$n.log"
    $stallMs = ($stalls | Measure-Object Ms -Sum).Sum
    [pscustomobject]@{
        Agents = $n; WorkOnMs = $workOnMs; AllWorkingS = $allWorking; AllDoneS = $allDone
        DargPrivMB = '{0} -> {1}' -f [math]::Round($base.Priv / 1MB), [math]::Round((& $peak Priv) / 1MB)
        DargPrivPerAgentMB = $(if ($n) { [math]::Round(((& $peak Priv) - $base.Priv) / 1MB / $n, 1) })
        Handles = '{0} -> {1}' -f $base.Handles, (& $peak Handles)
        Threads = '{0} -> {1}' -f $base.Threads, (& $peak Threads)
        DargCpuS = [math]::Round($cpu, 1); DargCpuPct = [math]::Round(100 * $cpu / $span, 1)
        Processes = (& $peak Kids); Python = (& $peak Python); AgentsPrivMB = [math]::Round((& $peak KidPriv) / 1MB)
        Stalls = $stalls.Count; StallMs = [int]$stallMs; Worst = [int](($stalls | Measure-Object Ms -Maximum).Maximum)
        StallPerMin = [math]::Round(60000 * $stallMs / [math]::Max(1, $span * 1000) / 1000, 2)
        ApiMsMedian = $(if ($apiMs.Count) { [math]::Round(($apiMs | Sort-Object)[[int]($apiMs.Count / 2)]) } else { $null })
        ApiMsWorst = $(if ($apiMs.Count) { [math]::Round(($apiMs | Measure-Object -Maximum).Maximum) } else { $null })
        TopSections = $top; CommitGB = '{0} -> {1}' -f $commit0, (Commit); Samples = $samples
    }
}

$results = [System.Collections.Generic.List[object]]::new()
foreach ($n in $Counts) {
    "== $n agents ($Rate tool calls/s each for $Seconds s$(if ($Touch) { ', rewriting cards' }))"
    $r = Run $n
    $results.Add($r)
    $r | Select-Object * -ExcludeProperty Samples | Format-List | Out-String -Width 220 | Write-Host
}

if ($GitWorktrees -gt 0) {
    # n card agents starting at once each add a worktree to the same repo. Times one add alone, then n at once, each on a
    # fresh shared clone of this repo, and counts any that fail (a lock refused, say).
    foreach ($k in @(1, $GitWorktrees)) {
        $repo = "$wt/.shots/scale-git-{0:HHmmss}-$k" -f (Get-Date)
        git clone -q --shared "$wt" $repo 2>$null
        # a clone that failed or was cut short leaves a folder git would climb out of, so the adds below would land in
        # this repo itself (they did once: ten worktrees and branches): go on only when the folder is its own repo
        $top = (git -C $repo rev-parse --show-toplevel 2>$null)
        if (-not $top -or [IO.Path]::GetFullPath($top) -ne [IO.Path]::GetFullPath($repo)) { throw "the clone into $repo didn't finish: nothing added" }
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $jobs = @(1..$k | ForEach-Object {
            Start-Process git -ArgumentList '-C', $repo, '-c', 'core.longpaths=true', 'worktree', 'add', '-q', "wt/c$_", '-b', "c$_", 'HEAD' -NoNewWindow -PassThru `
                -RedirectStandardError "$out/git-$_.err" })
        $jobs | ForEach-Object { $_.WaitForExit() }
        $secs = $sw.Elapsed.TotalSeconds
        $fails = @(for ($i = 0; $i -lt $jobs.Count; $i++) { if ($jobs[$i].ExitCode -ne 0) { (Get-Content -Raw -ErrorAction SilentlyContinue "$out/git-$($i + 1).err") } })
        $g = [pscustomobject]@{ GitWorktreesAtOnce = $k; Seconds = [math]::Round($secs, 1); Failed = $fails.Count; Errors = (($fails | Select-Object -First 3) -join ' | ') }
        $g | Format-List | Out-String -Width 220 | Write-Host
        $results.Add($g)
        cmd /c rd /s /q ($repo.Replace('/', [IO.Path]::DirectorySeparatorChar)) 2>$null
        Remove-Item -Force -ErrorAction SilentlyContinue "$out/git-*.err"
    }
}

$file = Join-Path $out ("{0:yyyyMMdd-HHmm}.json" -f (Get-Date))
$results | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $file -Encoding utf8
$results | Where-Object { $_.PSObject.Properties['Agents'] } | Format-Table Agents, WorkOnMs, AllWorkingS, AllDoneS, DargPrivMB, DargPrivPerAgentMB, Handles, Threads, DargCpuPct, Processes, AgentsPrivMB, Stalls, StallMs, Worst, ApiMsMedian, ApiMsWorst -AutoSize | Out-String -Width 240
"Written: $file"
