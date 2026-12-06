# What one Darg agent costs the machine (WOR-0292): starts N headless Claude Code sessions the way Darg starts an
# agent (claude -p over stream-json, --strict-mcp-config, the initialize control request), lets them settle, and
# reports per agent: processes (claude.exe and everything it started: MCP servers, hook shells, conhost), working
# set, private bytes (what counts against commit), CPU spent starting and CPU while idle. Each variant changes one
# thing Darg controls: the project's MCP servers (-Mcp, a --mcp-config file), the person's hooks (off through
# --settings {"disableAllHooks": true}, as a profile's Hooks: off does).
# -Turns also sends every session three short Haiku turns (one plain, one with a Read, one asking for git output
# filtered in the same command, which Bash answers with a grep | head pipeline; the bash variant names the Bash tool, as
# real agents mostly use it: 2352 of 3516 calls) all at once, and counts what each
# turn spawned and its CPU, children included, per agent. That costs a few Haiku turns; the rest spends nothing.
# Variants bash and darg (WOR-0313) are what Darg starts with the person's hooks and no MCP server: bash with Claude Code's
# Bash tool, as before WOR-0313; darg as Darg starts an agent on Windows now (Bash denied, the PowerShell tool on, and
# since WOR-0327 on one shared console rather than a conhost each: here the script's own console, as Darg's hidden one
# is in Darg; Consoles in the row counts the conhosts the sessions' trees hold at rest plus that shared one).
#   pwsh -NoProfile -File tools/perf/agent-cost.ps1                     # 1, 5, 12 agents, every variant, no turns
#   pwsh -NoProfile -File tools/perf/agent-cost.ps1 -Counts 1 -Turns     # adds the turn measurement
#   pwsh -NoProfile -File tools/perf/agent-cost.ps1 -Variants today,lean -Counts 12
#   pwsh -NoProfile -File tools/perf/agent-cost.ps1 -Variants bash,darg -Counts 1,10 -Turns   # WOR-0313's before and after
#   pwsh -NoProfile -File tools/perf/agent-cost.ps1 -HookBench           # one hook's cost, wrapped in bash or not
#   pwsh -NoProfile -File tools/perf/agent-cost.ps1 -Variants nomcp -Counts 1,5,10,20,40   # WOR-0315's sweep; a count
#       that would push commit past -MaxCommitPct (80) at -PerAgentMB (520) each is skipped and says so
# What Darg itself does per agent (UI thread, its memory, handles) is tools/perf/scale.ps1's, with fake agents.
# The findings: docs/agent-cost.md.
# Writes .shots/agent-cost/<time>.json beside the table it prints. Only processes it started are ever stopped.
param([string[]]$Counts = @('1', '5', '12'),
      [string[]]$Variants = @('today', 'nomcp', 'nohooks', 'lean'),   # also bash, darg
      [string]$Mcp,                         # an --mcp-config file for the variants with MCP (default: claude-draw's stdio shim)
      [int]$SettleSeconds = 15, [int]$IdleSeconds = 20, [int]$StartTimeout = 60,
      [switch]$Turns, [switch]$Detail, [string]$Claude,
      [switch]$HookBench, [int]$HookRuns = 10,
      [int]$MaxCommitPct = 80, [int]$PerAgentMB = 520)   # a count that would take commit past this isn't started (WOR-0315)
$ErrorActionPreference = 'Stop'
# pwsh -File hands "1,5" or "today,lean" over as one string
$Counts = @($Counts -split ',' | ForEach-Object { [int]$_ })
$Variants = @($Variants -split ',' | ForEach-Object { $_.Trim() })
$known = 'today', 'nomcp', 'nohooks', 'lean', 'bash', 'darg'
$bad = $Variants | Where-Object { $_ -notin $known }
if ($bad) { throw "Unknown variant: $($bad -join ', ') ($($known -join ', '))" }
$wt = (Resolve-Path "$PSScriptRoot/../..").Path
$out = Join-Path $wt '.shots/agent-cost'
New-Item -ItemType Directory -Force $out | Out-Null
if (-not $Claude) { $Claude = $env:CLAUDE_PATH; if (-not $Claude) { $Claude = (Get-Command claude -ErrorAction Stop).Source } }
if (-not $Mcp) {
    $Mcp = Join-Path $out 'mcp-draw.json'
    $draw = (Join-Path $HOME '.claude/skills/claude-draw/server/mcp.js').Replace('\', '/')
    "{ ""mcpServers"": { ""claude-draw"": { ""command"": ""node"", ""args"": [ ""$draw"" ] } } }" | Set-Content -LiteralPath $Mcp -Encoding utf8
}
$noHooks = Join-Path $out 'no-hooks.json'
'{"disableAllHooks": true}' | Set-Content -LiteralPath $noHooks -Encoding utf8
$cwd = Join-Path $out 'cwd'
New-Item -ItemType Directory -Force $cwd | Out-Null
'A small file for the Read turn.' | Set-Content -LiteralPath (Join-Path $cwd 'small.txt')

Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Snap {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PE { public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint f, uint p);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr h, ref PE e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr h, ref PE e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    // every process now: pid -> (parent, exe name); a few ms, unlike WMI
    public static Dictionary<int, Tuple<int, string>> All() {
        var d = new Dictionary<int, Tuple<int, string>>();
        var h = CreateToolhelp32Snapshot(2, 0);
        var e = new PE { dwSize = (uint)Marshal.SizeOf(typeof(PE)) };
        if (Process32FirstW(h, ref e)) do { d[(int)e.th32ProcessID] = Tuple.Create((int)e.th32ParentProcessID, e.szExeFile); } while (Process32NextW(h, ref e));
        CloseHandle(h);
        return d;
    }
    // A job of one session's own (WOR-0313): Windows keeps a process in its creator's job however its parent ends, so the
    // job's list holds the programs Git Bash runs as pipeline stages, whose parent id names a bash that is gone.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObjectW(IntPtr a, string n);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);
    [DllImport("kernel32.dll")] static extern bool QueryInformationJobObject(IntPtr j, int c, IntPtr info, int len, IntPtr ret);
    public static IntPtr Job(IntPtr process) { var j = CreateJobObjectW(IntPtr.Zero, null); if (j != IntPtr.Zero && !AssignProcessToJobObject(j, process)) { CloseHandle(j); return IntPtr.Zero; } return j; }
    public static List<int> Members(IntPtr job) {
        var l = new List<int>(); if (job == IntPtr.Zero) return l;
        int size = 8 + 8 * 4096; var buf = Marshal.AllocHGlobal(size);
        try { if (QueryInformationJobObject(job, 3, buf, size, IntPtr.Zero)) { int n = Marshal.ReadInt32(buf, 4); for (int i = 0; i < n; i++) l.Add((int)Marshal.ReadIntPtr(buf, 8 + i * IntPtr.Size)); } }
        finally { Marshal.FreeHGlobal(buf); }
        return l;
    }
}
'@
$jobs = @{}   # session pid -> its job

# Every process seen under our sessions, held open so a hook shell that has already exited still says its CPU.
$seen = @{}   # pid -> @{ Proc; Name; Root; PeakWs; PeakPriv }
function Track([int[]]$roots) {
    $all = [Snap]::All()
    $set = [System.Collections.Generic.HashSet[int]]::new()
    foreach ($r in $roots) { [void]$set.Add($r); if ($jobs.ContainsKey($r)) { foreach ($m in [Snap]::Members($jobs[$r])) { [void]$set.Add($m) } } }
    # Git Bash runs a pipeline stage by forking a bash that execs the program and exits, so grep or head names a parent
    # that is gone (WOR-0312). So a process seen earlier that has exited, its id not yet reused, still counts as a parent.
    foreach ($id in @($seen.Keys)) { if (-not $all.ContainsKey($id)) { [void]$set.Add($id) } }
    # A child counts only if it started after its parent: a hook shell's id, once it exits, is soon another program's
    # (WOR-0313: a 10-agent run counted other agents' dotnet and Darg.Desktop that way), and its children then
    # name that id as their parent.
    $starts = @{}
    $startOf = { param($id) if (-not $starts.ContainsKey($id)) { $starts[$id] = $(if ($seen.ContainsKey($id)) { try { $seen[$id].Proc.StartTime } catch { $null } } else { try { [System.Diagnostics.Process]::GetProcessById($id).StartTime } catch { $null } }) }; $starts[$id] }
    $grew = $true
    while ($grew) {
        $grew = $false
        foreach ($kv in $all.GetEnumerator()) {
            if ($set.Contains($kv.Value.Item1) -and -not $set.Contains($kv.Key)) {
                $child = & $startOf $kv.Key; $parent = & $startOf $kv.Value.Item1
                if ($child -and $parent -and $child -lt $parent) { continue }
                [void]$set.Add($kv.Key); $grew = $true
            }
        }
    }
    foreach ($id in $set) {
        if (-not $seen.ContainsKey($id) -and $all.ContainsKey($id)) {
            try {
                $p = [System.Diagnostics.Process]::GetProcessById($id); $null = $p.Handle
                $seen[$id] = @{ Proc = $p; Name = $all[$id].Item2; PeakWs = 0L; PeakPriv = 0L; Cmd = $null }
                # what a shell or node ran: the script's name says which hook or server it was
                # (-Detail only: a WMI read takes ~100 ms, which slows the loop enough to miss short-lived shells)
                if ($Detail -and $all[$id].Item2 -in 'powershell.exe', 'pwsh.exe', 'claude.exe', 'node.exe') {
                    $seen[$id].Cmd = (Get-CimInstance Win32_Process -Filter "ProcessId=$id" -ErrorAction SilentlyContinue).CommandLine
                }
            } catch {}
        }
        if ($seen.ContainsKey($id)) {
            $s = $seen[$id]
            try { $s.Proc.Refresh(); if ($s.Proc.WorkingSet64 -gt $s.PeakWs) { $s.PeakWs = $s.Proc.WorkingSet64 }; if ($s.Proc.PrivateMemorySize64 -gt $s.PeakPriv) { $s.PeakPriv = $s.Proc.PrivateMemorySize64 } } catch {}
        }
    }
    $set
}
function Cpu($pids) { $t = 0.0; foreach ($id in $pids) { if ($seen.ContainsKey($id)) { try { $t += $seen[$id].Proc.TotalProcessorTime.TotalSeconds } catch {} } }; $t }

function ArgsFor([string]$variant) {
    $a = @('-p', '--input-format', 'stream-json', '--output-format', 'stream-json', '--verbose', '--include-partial-messages',
           '--permission-prompt-tool', 'stdio', '--model', 'haiku', '--no-session-persistence', '--strict-mcp-config')
    if ($variant -in 'today', 'nohooks') { $a += @('--mcp-config', $Mcp) }
    if ($variant -in 'nohooks', 'lean') { $a += @('--settings', $noHooks) }
    if ($variant -eq 'darg') { $a += [Darg]::ShellArgs }
    $a
}
# What Darg adds on Windows (WOR-0313, AgentShell.Args and AgentShell.Env in Core), kept here by hand: change both together.
class Darg {
    static [string[]] $ShellArgs = @('--disallowedTools', 'Bash')
    static [hashtable] $ShellEnv = @{ CLAUDE_CODE_USE_POWERSHELL_TOOL = '1' }
}

function Start-Agent([string]$variant) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new($Claude)
    $psi.WorkingDirectory = $cwd; $psi.UseShellExecute = $false
    # WOR-0327: Darg starts claude on its one shared console (SharedConsole.Use), so darg inherits this script's
    $psi.CreateNoWindow = $variant -ne 'darg'
    $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    foreach ($x in ArgsFor $variant) { $psi.ArgumentList.Add($x) }
    if ($variant -eq 'darg') { foreach ($k in [Darg]::ShellEnv.Keys) { $psi.Environment[$k] = [Darg]::ShellEnv[$k] } }
    $p = [System.Diagnostics.Process]::Start($psi)
    $jobs[$p.Id] = [Snap]::Job($p.Handle)
    $lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new()
    $null = Register-ObjectEvent -InputObject $p -EventName OutputDataReceived -MessageData $lines -Action { if ($EventArgs.Data) { $Event.MessageData.Enqueue($EventArgs.Data) } }
    $null = Register-ObjectEvent -InputObject $p -EventName ErrorDataReceived -Action { }
    $p.BeginOutputReadLine(); $p.BeginErrorReadLine()
    $p.StandardInput.WriteLine('{"type":"control_request","request_id":"init","request":{"subtype":"initialize"}}')
    $p.StandardInput.Flush()
    [pscustomobject]@{ Proc = $p; Lines = $lines; Started = [DateTime]::UtcNow; Ready = $null }
}
function Has($agent, [string]$pattern) { foreach ($l in $agent.Lines.ToArray()) { if ($l -match $pattern) { return $true } }; $false }

function Stop-Agents($agents) {
    $ids = Track ($agents | ForEach-Object { $_.Proc.Id })
    foreach ($a in $agents) { try { $a.Proc.StandardInput.Close() } catch {} }
    Start-Sleep -Milliseconds 500
    foreach ($id in $ids) { try { Stop-Process -Id $id -Force -ErrorAction Stop } catch {} }
    Get-EventSubscriber | Unregister-Event -ErrorAction SilentlyContinue
}

function Summarise($pids) {
    $rows = foreach ($id in $pids) { if ($seen.ContainsKey($id)) { $s = $seen[$id]; $alive = $true; try { $alive = -not $s.Proc.HasExited } catch {}
        [pscustomobject]@{ Name = $s.Name; Alive = $alive; Ws = $(if ($alive) { $s.Proc.WorkingSet64 } else { 0 }); Priv = $(if ($alive) { $s.Proc.PrivateMemorySize64 } else { 0 }); PeakWs = $s.PeakWs } } }
    $rows
}

# One turn sent to every agent at once; what they spawned is summed and, in Spawned, divided by the agent count.
# Leftover counts what the turn started that is still running once every agent's turn has ended and its Stop hooks ran.
function Turn($agents, [string]$text) {
    $agents = @($agents)
    $roots = @($agents | ForEach-Object { $_.Proc.Id })
    $before = @(Track $roots) + @($seen.Keys)   # what ran before this turn, exited or not, isn't the turn's
    $cpu0 = Cpu $roots
    $n0 = @($agents | ForEach-Object { $_.Lines.Count })
    $msg = @{ type = 'user'; message = @{ role = 'user'; content = $text } } | ConvertTo-Json -Compress -Depth 5
    foreach ($a in $agents) { $a.Proc.StandardInput.WriteLine($msg); $a.Proc.StandardInput.Flush() }
    $t = [Diagnostics.Stopwatch]::StartNew(); $done = $false; $peak = 0L
    $tree = { param($ids) $w = 0L; foreach ($id in $ids) { try { if (-not $seen[$id].Proc.HasExited) { $w += $seen[$id].Proc.WorkingSet64 } } catch {} }; $w }
    $finished = @{}
    while ($t.Elapsed.TotalSeconds -lt 180) {
        $w = & $tree (Track $roots); if ($w -gt $peak) { $peak = $w }
        for ($i = 0; $i -lt $agents.Count; $i++) {
            if (-not $finished[$i] -and ($agents[$i].Lines.ToArray() | Select-Object -Skip $n0[$i] | Where-Object { $_ -match '"type":"result"' })) { $finished[$i] = $true }
        }
        if ($finished.Count -eq $agents.Count) { $done = $true; break }
        Start-Sleep -Milliseconds 40
    }
    for ($i = 0; $i -lt 40; $i++) { $w = & $tree (Track $roots); if ($w -gt $peak) { $peak = $w }; Start-Sleep -Milliseconds 50 }   # Stop hooks run after the result line
    $after = @($seen.Keys | Where-Object { $_ -notin $before -and $_ -notin $roots })
    $per = { param($n) if ($agents.Count -eq 1) { "$n" } else { '{0:0.#}' -f ($n / $agents.Count) } }
    $spawned = $after | ForEach-Object { $seen[$_].Name } | Group-Object | Sort-Object Name | ForEach-Object { "$(& $per $_.Count)x $($_.Name)" }
    $leftover = $after | Where-Object { try { -not $seen[$_].Proc.HasExited } catch { $false } } | ForEach-Object { $seen[$_].Name } | Group-Object | ForEach-Object { "$($_.Count)x $($_.Name)" }
    $tools = foreach ($i in 0..($agents.Count - 1)) {
        foreach ($l in ($agents[$i].Lines.ToArray() | Select-Object -Skip $n0[$i])) { foreach ($m in [regex]::Matches($l, '"type":"tool_use","id":"[^"]+","name":"([^"]+)"')) { $m.Groups[1].Value } }
    }
    $toolsUsed = $tools | Group-Object | ForEach-Object { "$($_.Count)x $($_.Name)" }
    $childCpu = 0.0; $byName = @{}
    foreach ($id in $after) { try { $c = $seen[$id].Proc.TotalProcessorTime.TotalSeconds; $childCpu += $c; $byName[$seen[$id].Name] = $byName[$seen[$id].Name] + $c } catch {} }
    # which children the CPU went to (WOR-0293): hook shells against Claude Code's own git and the like
    $cpuBy = ($byName.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { '{0} {1:N2} s' -f $_.Key, $_.Value }) -join ', '
    $claudeCpu = (Cpu $roots)
    $commands = $after | Where-Object { $seen[$_].Cmd } | ForEach-Object {
        $c = $seen[$_].Cmd
        if ($c -match '([\w.-]+\.(ps1|js|py))\b') { $Matches[1] } else { $c.Substring(0, [math]::Min(60, $c.Length)) }
    } | Group-Object | ForEach-Object { "$($_.Count)x $($_.Name)" }
    [pscustomobject]@{ Commands = ($commands -join ', '); Done = $done; Seconds = [math]::Round($t.Elapsed.TotalSeconds, 1); Spawned = ($spawned -join ', ');
        Tools = ($toolsUsed -join ', '); Leftover = ($leftover -join ', ');
        ClaudeCpu = [math]::Round($claudeCpu - $cpu0, 2); ChildCpu = [math]::Round($childCpu, 2); ChildCpuBy = $cpuBy; PeakTreeMB = [math]::Round($peak / 1MB) }
}

# -HookBench: what one command hook costs, in the shapes Claude Code can run it. On Windows with Git Bash a hook's
# `command` runs as bash -c "<command>" (Git's bash.exe starting usr/bin/bash.exe); with `args` (exec form) the
# program is started directly. Each shape runs -HookRuns times; CPU is the whole tree's, children included.
if ($HookBench) {
    $bash = Join-Path ${env:ProgramFiles} 'Git/bin/bash.exe'
    $ps51 = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    $pwsh7 = (Get-Command pwsh -ErrorAction SilentlyContinue).Source
    $shapes = [ordered]@{
        'bash -c powershell.exe (settings today)' = @($bash, '-c', 'powershell.exe -NoProfile -NonInteractive -Command exit')
        'powershell.exe direct (exec form)'       = @($ps51, '-NoProfile', '-NonInteractive', '-Command', 'exit')
        'pwsh 7 direct (exec form)'               = @($pwsh7, '-NoProfile', '-NonInteractive', '-Command', 'exit')
        'bash -c true (the wrapper alone)'        = @($bash, '-c', 'true')
    }
    $rows = foreach ($name in $shapes.Keys) {
        $cmd = $shapes[$name]; if (-not $cmd[0]) { continue }
        $cpu = 0.0; $wall = 0.0; $procs = 0; $peak = 0L
        for ($i = 0; $i -lt $HookRuns; $i++) {
            $seen.Clear()
            $psi = [System.Diagnostics.ProcessStartInfo]::new($cmd[0]); $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
            $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true
            foreach ($x in $cmd[1..($cmd.Count - 1)]) { $psi.ArgumentList.Add($x) }
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $p = [System.Diagnostics.Process]::Start($psi); $p.StandardInput.Close()
            while (-not $p.HasExited) {
                $ids = Track @($p.Id); $w = 0L; foreach ($id in $ids) { try { $w += $seen[$id].Proc.WorkingSet64 } catch {} }; if ($w -gt $peak) { $peak = $w }
                Start-Sleep -Milliseconds 10
            }
            $wall += $sw.Elapsed.TotalSeconds
            $cpu += $p.TotalProcessorTime.TotalSeconds + (Cpu @($seen.Keys | Where-Object { $_ -ne $p.Id }))
            $procs += 1 + @($seen.Keys | Where-Object { $_ -ne $p.Id }).Count
        }
        [pscustomobject]@{ Shape = $name; CpuS = [math]::Round($cpu / $HookRuns, 3); WallS = [math]::Round($wall / $HookRuns, 2);
            Processes = [math]::Round($procs / $HookRuns, 1); PeakMB = [math]::Round($peak / 1MB) }
    }
    $rows | Format-Table -AutoSize | Out-String -Width 200
    $rows | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out ("hooks-{0:yyyyMMdd-HHmm}.json" -f (Get-Date))) -Encoding utf8
    return
}

$results = [System.Collections.Generic.List[object]]::new()
$commit ={ $os = Get-CimInstance Win32_OperatingSystem; ($os.TotalVirtualMemorySize - $os.FreeVirtualMemory) * 1KB }
"claude: $Claude ($((& $Claude --version) -join ' '))"
foreach ($v in $Variants) {
    foreach ($n in $Counts) {
        $seen.Clear()
        $c0 = & $commit
        # WOR-0315: a real session is ~500 MB of commit and the 2026-11-20 bluescreen was commit running out, so a count
        # that would take the machine past -MaxCommitPct isn't started; its row says so and the next count is tried
        $limitB = [double](Get-CimInstance Win32_OperatingSystem).TotalVirtualMemorySize * 1024
        $wouldB = [double]$c0 + [double]$n * $PerAgentMB * 1048576
        if (100 * $wouldB / $limitB -gt $MaxCommitPct) {
            $skip = [pscustomobject]@{ Variant = $v; Agents = $n; Ready = 'skipped'
                Live = ('commit {0:N1} GB of {1:N1}; {2} more sessions at ~{3} MB would be {4:N0}%, over -MaxCommitPct {5}' -f ($c0 / 1GB), ($limitB / 1GB), $n, $PerAgentMB, (100 * $wouldB / $limitB), $MaxCommitPct) }
            $results.Add($skip); Write-Host "$v x$n skipped: $($skip.Live)"
            continue
        }
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $agents = @(1..$n | ForEach-Object { Start-Agent $v })
        $roots = $agents | ForEach-Object { $_.Proc.Id }
        while ($clock.Elapsed.TotalSeconds -lt $StartTimeout) {
            $null = Track $roots
            foreach ($a in $agents) { if (-not $a.Ready -and (Has $a '"request_id":"init"')) { $a.Ready = $clock.Elapsed.TotalSeconds } }
            if (-not ($agents | Where-Object { -not $_.Ready })) { break }
            Start-Sleep -Milliseconds 100
        }
        $settle = [Diagnostics.Stopwatch]::StartNew()
        while ($settle.Elapsed.TotalSeconds -lt $SettleSeconds) { $null = Track $roots; Start-Sleep -Milliseconds 250 }
        $ids = @(Track $roots)
        $startCpu = Cpu $seen.Keys
        Start-Sleep -Seconds $IdleSeconds
        $ids = @(Track $roots)
        $idleCpu = (Cpu $seen.Keys) - $startCpu
        $c1 = & $commit
        $rows = Summarise $ids
        $live = $rows | Where-Object Alive
        $kinds = ($live | Group-Object Name | Sort-Object Name | ForEach-Object { "$($_.Count)x $($_.Name)" }) -join ', '
        $everSpawned = ($seen.Values | Where-Object { $_.Name -ne 'claude.exe' } | Group-Object Name | ForEach-Object { "$($_.Count)x $($_.Name)" }) -join ', '
        $ready = @($agents | Where-Object Ready | ForEach-Object Ready)
        $r = [pscustomobject]@{
            Variant = $v; Agents = $n
            Ready = "$($ready.Count)/$n"
            ReadyS = $(if ($ready.Count) { '{0:N1}/{1:N1}' -f ($ready | Measure-Object -Average).Average, ($ready | Measure-Object -Maximum).Maximum } else { '-' })
            ProcsPerAgent = [math]::Round($live.Count / $n, 1)
            WsMBPerAgent = [math]::Round((($live | Measure-Object Ws -Sum).Sum / 1MB) / $n)
            PrivMBPerAgent = [math]::Round((($live | Measure-Object Priv -Sum).Sum / 1MB) / $n)
            ClaudePrivMB = [math]::Round((($live | Where-Object Name -eq 'claude.exe' | Measure-Object Priv -Sum).Sum / 1MB) / $n)
            StartCpuSPerAgent = [math]::Round($startCpu / $n, 2)
            IdleCpuPct = [math]::Round(100 * $idleCpu / $IdleSeconds, 2)
            CommitMB = [math]::Round(($c1 - $c0) / 1MB)
            Consoles = @($live | Where-Object Name -eq 'conhost.exe').Count + $(if ($v -eq 'darg') { 1 } else { 0 })
            Live = $kinds; EverSpawned = $everSpawned
        }
        if ($Turns) {
            $r | Add-Member TurnPlain (Turn $agents 'Reply with only the word ok.')
            $r | Add-Member TurnRead (Turn $agents 'Use the Read tool on small.txt, then reply with only the word ok.')
            $r | Add-Member TurnShell (Turn $agents "$(if ($v -eq 'bash') { 'With the Bash tool' } else { 'In a shell' }), run git log --oneline -40 and keep only the first three lines that mention WOR, filtering in that same command. Reply with those three lines and nothing else.")
        }
        $results.Add($r)
        $r | Format-List | Out-String -Width 200 | Write-Host
        Stop-Agents $agents
        Start-Sleep -Seconds 3
    }
}
$file = Join-Path $out ("{0:yyyyMMdd-HHmm}.json" -f (Get-Date))
$results | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $file -Encoding utf8
$results | Format-Table Variant, Agents, Ready, ReadyS, ProcsPerAgent, WsMBPerAgent, PrivMBPerAgent, ClaudePrivMB, StartCpuSPerAgent, IdleCpuPct, CommitMB, Consoles -AutoSize | Out-String -Width 200
"Written: $file"
