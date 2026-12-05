# What one Darg agent costs the machine (WOR-0292): starts N headless Claude Code sessions the way Darg starts an
# agent (claude -p over stream-json, --strict-mcp-config, the initialize control request), lets them settle, and
# reports per agent: processes (claude.exe and everything it started: MCP servers, hook shells, conhost), working
# set, private bytes (what counts against commit), CPU spent starting and CPU while idle. Each variant changes one
# thing Darg controls: the project's MCP servers (-Mcp, a --mcp-config file), the person's hooks (off through
# --settings {"disableAllHooks": true}, as a profile's Hooks: off does).
# -Turns also sends the first session of each variant at N=1 two short Haiku turns (one plain, one with a Read) and
# counts what each turn spawned and its CPU, children included. That costs a few Haiku turns; the rest spends nothing.
#   pwsh -NoProfile -File tools/perf/agent-cost.ps1                     # 1, 5, 12 agents, every variant, no turns
#   pwsh -NoProfile -File tools/perf/agent-cost.ps1 -Counts 1 -Turns     # adds the turn measurement
#   pwsh -NoProfile -File tools/perf/agent-cost.ps1 -Variants today,lean -Counts 12
#   pwsh -NoProfile -File tools/perf/agent-cost.ps1 -HookBench           # one hook's cost, wrapped in bash or not
# The findings: docs/agent-cost.md.
# Writes .shots/agent-cost/<time>.json beside the table it prints. Only processes it started are ever stopped.
param([string[]]$Counts = @('1', '5', '12'),
      [string[]]$Variants = @('today', 'nomcp', 'nohooks', 'lean'),
      [string]$Mcp,                         # an --mcp-config file for the variants with MCP (default: claude-draw's stdio shim)
      [int]$SettleSeconds = 15, [int]$IdleSeconds = 20, [int]$StartTimeout = 60,
      [switch]$Turns, [switch]$Detail, [string]$Claude,
      [switch]$HookBench, [int]$HookRuns = 10)
$ErrorActionPreference = 'Stop'
# pwsh -File hands "1,5" or "today,lean" over as one string
$Counts = @($Counts -split ',' | ForEach-Object { [int]$_ })
$Variants = @($Variants -split ',' | ForEach-Object { $_.Trim() })
$bad = $Variants | Where-Object { $_ -notin 'today', 'nomcp', 'nohooks', 'lean' }
if ($bad) { throw "Unknown variant: $($bad -join ', ') (today, nomcp, nohooks, lean)" }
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
}
'@

# Every process seen under our sessions, held open so a hook shell that has already exited still says its CPU.
$seen = @{}   # pid -> @{ Proc; Name; Root; PeakWs; PeakPriv }
function Track([int[]]$roots) {
    $all = [Snap]::All()
    $set = [System.Collections.Generic.HashSet[int]]::new()
    foreach ($r in $roots) { [void]$set.Add($r) }
    $grew = $true
    while ($grew) {
        $grew = $false
        foreach ($kv in $all.GetEnumerator()) { if ($set.Contains($kv.Value.Item1) -and $set.Add($kv.Key)) { $grew = $true } }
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
    $a
}

function Start-Agent([string]$variant) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new($Claude)
    $psi.WorkingDirectory = $cwd; $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
    $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    foreach ($x in ArgsFor $variant) { $psi.ArgumentList.Add($x) }
    $p = [System.Diagnostics.Process]::Start($psi)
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

function Turn($agent, [string]$text) {
    $roots = @($agent.Proc.Id)
    $before = @(Track $roots) + @($seen.Keys)   # what ran before this turn, exited or not, isn't the turn's
    $cpu0 = Cpu @($agent.Proc.Id)
    $n0 = $agent.Lines.Count
    $msg = @{ type = 'user'; message = @{ role = 'user'; content = $text } } | ConvertTo-Json -Compress -Depth 5
    $agent.Proc.StandardInput.WriteLine($msg); $agent.Proc.StandardInput.Flush()
    $t = [Diagnostics.Stopwatch]::StartNew(); $done = $false; $peak = 0L
    $tree = { param($ids) $w = 0L; foreach ($id in $ids) { try { if (-not $seen[$id].Proc.HasExited) { $w += $seen[$id].Proc.WorkingSet64 } } catch {} }; $w }
    while ($t.Elapsed.TotalSeconds -lt 120) {
        $w = & $tree (Track $roots); if ($w -gt $peak) { $peak = $w }
        $new = $agent.Lines.ToArray() | Select-Object -Skip $n0
        if ($new | Where-Object { $_ -match '"type":"result"' }) { $done = $true; break }
        Start-Sleep -Milliseconds 40
    }
    for ($i = 0; $i -lt 40; $i++) { $w = & $tree (Track $roots); if ($w -gt $peak) { $peak = $w }; Start-Sleep -Milliseconds 50 }   # Stop hooks run after the result line
    $after = @($seen.Keys | Where-Object { $_ -notin $before -and $_ -ne $agent.Proc.Id })
    $spawned = $after | ForEach-Object { $seen[$_].Name } | Group-Object | ForEach-Object { "$($_.Count)x $($_.Name)" }
    $childCpu = 0.0; $byName = @{}
    foreach ($id in $after) { try { $c = $seen[$id].Proc.TotalProcessorTime.TotalSeconds; $childCpu += $c; $byName[$seen[$id].Name] = $byName[$seen[$id].Name] + $c } catch {} }
    # which children the CPU went to (WOR-0293): hook shells against Claude Code's own git and the like
    $cpuBy = ($byName.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { '{0} {1:N2} s' -f $_.Key, $_.Value }) -join ', '
    $claudeCpu = (Cpu @($agent.Proc.Id))
    $commands = $after | Where-Object { $seen[$_].Cmd } | ForEach-Object {
        $c = $seen[$_].Cmd
        if ($c -match '([\w.-]+\.(ps1|js|py))\b') { $Matches[1] } else { $c.Substring(0, [math]::Min(60, $c.Length)) }
    } | Group-Object | ForEach-Object { "$($_.Count)x $($_.Name)" }
    [pscustomobject]@{ Commands = ($commands -join ', '); Done = $done; Seconds = [math]::Round($t.Elapsed.TotalSeconds, 1); Spawned = ($spawned -join ', ');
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
            Live = $kinds; EverSpawned = $everSpawned
        }
        if ($Turns -and $n -eq 1) {
            $r | Add-Member TurnPlain (Turn $agents[0] 'Reply with only the word ok.')
            $r | Add-Member TurnRead (Turn $agents[0] 'Use the Read tool on small.txt, then reply with only the word ok.')
        }
        $results.Add($r)
        $r | Format-List | Out-String -Width 200 | Write-Host
        Stop-Agents $agents
        Start-Sleep -Seconds 3
    }
}
$file = Join-Path $out ("{0:yyyyMMdd-HHmm}.json" -f (Get-Date))
$results | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $file -Encoding utf8
$results | Format-Table Variant, Agents, Ready, ReadyS, ProcsPerAgent, WsMBPerAgent, PrivMBPerAgent, ClaudePrivMB, StartCpuSPerAgent, IdleCpuPct, CommitMB -AutoSize | Out-String -Width 200
"Written: $file"
