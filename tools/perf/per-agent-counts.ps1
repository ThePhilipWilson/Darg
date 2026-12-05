# What Darg does more of per agent (WOR-0314): runs tools/perf/load.ps1 at each -Counts and, beside it, counts
#   - every git process Darg starts (a git.exe shim first on PATH logs each call, then runs the real git),
#   - writes to the instance's small files (running-agents.json, was-running.json, usage.json), agent.json saves and
#     the conversation copies into each agent's session/ folder (count and bytes), from a FileSystemWatcher on the
#     throwaway instance (events within 50 ms on one file count as one write),
#   - Darg's own process every second: working set, private bytes, threads, handles, live child processes,
# and prints a table per count. Fake agents write a conversation (CLAUDE_CONFIG_DIR is set) so SessionCarry runs.
# Build Darg first (dotnet build). Keeps everything in -Out (default .shots/per-agent-counts/<time>).
#   pwsh -NoProfile -File tools/perf/per-agent-counts.ps1 -Counts 1,5,10
param([string[]]$Counts = @('1', '5', '10'), [int]$Wait = 70, [int]$Seconds = 50, [double]$Rate = 5, [string]$Board, [string]$Out, [switch]$Branches)
$ErrorActionPreference = 'Stop'
$Counts = @($Counts -split ',' | ForEach-Object { [int]$_ })
$wt = (Resolve-Path "$PSScriptRoot/../..").Path
if (-not $Out) { $Out = Join-Path $wt ".shots/per-agent-counts/$(Get-Date -Format yyyyMMdd-HHmm)" }
New-Item -ItemType Directory -Force $Out | Out-Null
$home2 = Join-Path $wt '.shots/perf-home'

# the git shim: a tiny console app that logs its arguments and runs the real git with the same handles
$shimDir = Join-Path $wt '.shots/git-shim'
$shimExe = Join-Path $shimDir 'bin/git.exe'
if (-not (Test-Path $shimExe)) {
    New-Item -ItemType Directory -Force $shimDir | Out-Null
    @'
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
<AssemblyName>git</AssemblyName><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup></Project>
'@ | Set-Content "$shimDir/git-shim.csproj"
    @'
using System.Diagnostics;
var log = Environment.GetEnvironmentVariable("GIT_SHIM_LOG");
if (log is not null) try { File.AppendAllText(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}\t{string.Join(' ', args)}\n"); } catch { }
var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("GIT_SHIM_REAL")!) { UseShellExecute = false };
foreach (var a in args) psi.ArgumentList.Add(a);
using var p = Process.Start(psi)!;
p.WaitForExit();
return p.ExitCode;
'@ | Set-Content "$shimDir/Program.cs"
    @'
<configuration><fallbackPackageFolders><clear /></fallbackPackageFolders>
<packageSources><clear /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>
'@ | Set-Content "$shimDir/NuGet.config"
    dotnet build "$shimDir/git-shim.csproj" -o "$shimDir/bin" -nodeReuse:false -v q | Out-Null
    if (-not (Test-Path $shimExe)) { throw "the git shim didn't build" }
}
$env:GIT_SHIM_REAL = (Get-Command git.exe -CommandType Application | Select-Object -First 1).Source
$env:PATH = "$shimDir/bin;$env:PATH"
$env:DARG_PERF_SECONDS = '10'
$env:CLAUDE_CONFIG_DIR = Join-Path $home2 '_claude'

# -Branches: each card load.ps1 will start gets a branch with a commit no remote has, and its worktree, as a real
# card agent leaves them, so the git Darg runs at each turn end (CardTravel.AfterTurn) runs in full
if ($Branches) {
    $repo = Join-Path $home2 'proj/repo'
    New-Item -ItemType Directory -Force $repo | Out-Null
    if (-not (Test-Path "$repo/.git")) { git -C $repo init -q }
    if (-not (git -C $repo rev-parse --verify --quiet HEAD)) { 'perf' | Set-Content "$repo/README.md"; git -C $repo add README.md; git -C $repo -c user.name=perf -c user.email=perf@example.com commit -qm init }
    $first = Get-ChildItem $Board -Directory | Select-Object -First 1
    $ids = @(Get-ChildItem "$($first.FullName)/items" -Filter *.md | ForEach-Object { ($_.BaseName -split ' - ')[0] } | Sort-Object | Select-Object -First ($Counts | Measure-Object -Maximum).Maximum)
    foreach ($id in $ids) {
        $b = $id.ToLowerInvariant(); $tree = "$repo/.claude/worktrees/$b"
        if (Test-Path $tree) { continue }
        git -C $repo worktree add -q $tree -b $b 2>$null
        "work on $id" | Set-Content "$tree/$b.txt"; git -C $tree add "$b.txt"; git -C $tree -c user.name=perf -c user.email=perf@example.com commit -qm $id
    }
}
$rows = @()
foreach ($n in $Counts) {
    $tag = "n$n"
    $gitLog = Join-Path $Out "$tag-git.log"; Remove-Item -ErrorAction SilentlyContinue $gitLog
    $env:GIT_SHIM_LOG = $gitLog
    foreach ($f in 'perf.log', 'agents.log', 'running-agents.json', 'was-running.json', 'usage.json') { Remove-Item -Force -ErrorAction SilentlyContinue (Join-Path $home2 $f) }
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue (Join-Path $home2 'proj/repo/.darg'), $env:CLAUDE_CONFIG_DIR
    New-Item -ItemType Directory -Force $env:CLAUDE_CONFIG_DIR | Out-Null
    $load = Get-Counter '\PhysicalDisk(_Total)\% Disk Time', '\Processor(_Total)\% Processor Time' -SampleInterval 2 -MaxSamples 1
    $before = ($load.CounterSamples | ForEach-Object { '{0:N0}%' -f $_.CookedValue }) -join ' disk, ' + ' CPU'

    # file writes, from a watcher on the instance: Darg writes these through a temp file it then renames, so each
    # temp file created is one write (usage.json is written in place: there, events within 50 ms are one write)
    $writes = [Collections.Concurrent.ConcurrentQueue[object]]::new()
    $fsw = [IO.FileSystemWatcher]::new($home2); $fsw.IncludeSubdirectories = $true; $fsw.InternalBufferSize = 65536
    $fsw.NotifyFilter = [IO.NotifyFilters]'FileName, LastWrite, Size'
    $act = {
        $size = $null
        if ($EventArgs.ChangeType -eq 'Renamed' -and $EventArgs.FullPath -match '[\\/]session[\\/][^\\/]+\.jsonl$') { try { $size = (Get-Item -LiteralPath $EventArgs.FullPath).Length } catch { } }
        $Event.MessageData.Enqueue([pscustomobject]@{ t = [DateTime]::Now; type = "$($EventArgs.ChangeType)"; path = $EventArgs.FullPath; size = $size })
    }
    $subs = @('Changed', 'Created', 'Renamed') | ForEach-Object { Register-ObjectEvent $fsw $_ -Action $act -MessageData $writes }
    $lost = [ref]0
    $subs += Register-ObjectEvent $fsw Error -Action { $Event.MessageData.Value++ } -MessageData $lost
    $fsw.EnableRaisingEvents = $true

    # Darg's process, sampled every second from a job until it ends
    $sampler = Start-ThreadJob -ArgumentList $wt -ScriptBlock {
        param($wt)
        $exe = "$wt/src/Darg.Desktop/bin/Debug/net10.0-windows10.0.19041.0/Darg.Desktop.exe"
        $p = $null
        for ($i = 0; $i -lt 60 -and -not $p; $i++) { Start-Sleep -Milliseconds 500; $p = Get-Process Darg.Desktop -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Resolve-Path $exe).Path } | Select-Object -First 1 }
        if (-not $p) { return }
        while (-not $p.HasExited) {
            $p.Refresh()
            $kids = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id)" -ErrorAction SilentlyContinue).Count
            [pscustomobject]@{ t = Get-Date; ws = $p.WorkingSet64 / 1MB; priv = $p.PrivateMemorySize64 / 1MB; threads = $p.Threads.Count; handles = $p.HandleCount; kids = $kids }
            Start-Sleep -Seconds 1
        }
    }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $args2 = @('-NoProfile', '-File', "$PSScriptRoot/load.ps1", '-Cards', $n, '-Wait', $Wait, '-Seconds', $Seconds, '-Rate', $Rate, '-Touch', '-StallMs', '100')
    if ($Board) { $args2 += @('-Board', $Board) }
    pwsh @args2 *> (Join-Path $Out "$tag-load.txt")
    $run = $sw.Elapsed.TotalMinutes
    $samples = @(Receive-Job $sampler -Wait -AutoRemoveJob)
    $fsw.EnableRaisingEvents = $false; $subs | ForEach-Object { Unregister-Event $_.Name }; $fsw.Dispose()
    foreach ($f in 'perf.log', 'agents.log', 'stalls.log', 'crash.log') { if (Test-Path "$home2/$f") { Copy-Item "$home2/$f" (Join-Path $Out "$tag-$f") } }

    $w = @{ running = 0; wasrunning = 0; usage = 0; agentjson = 0; copies = 0 }; $copyBytes = 0L; $lastUsage = [DateTime]::MinValue
    foreach ($e in @($writes.ToArray())) {
        $name = Split-Path $e.path -Leaf
        if ($e.type -eq 'Created' -and $name -eq 'running-agents.json.tmp') { $w.running++ }
        elseif ($e.type -eq 'Created' -and $name -eq 'was-running.json.tmp') { $w.wasrunning++ }
        elseif ($e.type -eq 'Created' -and $name -eq 'agent.json.tmp') { $w.agentjson++ }
        elseif ($e.type -eq 'Created' -and $name -like '*.jsonl.copying') { $w.copies++ }
        elseif ($e.type -eq 'Renamed' -and $null -ne $e.size) { $copyBytes += $e.size }
        elseif ($name -eq 'usage.json' -and ($e.t - $lastUsage).TotalMilliseconds -ge 50) { $w.usage++; $lastUsage = $e.t }
    }
    $git = @(if (Test-Path $gitLog) { Get-Content $gitLog })
    $gitBy = $git | ForEach-Object { $a = @(($_ -split "`t")[1] -split ' '); $i = 0; while ($i -lt $a.Count -and $a[$i] -like '-*') { $i += $(if ($a[$i] -in '-c', '-C') { 2 } else { 1 }) }; $a[$i] } | Group-Object | Sort-Object Count -Descending | Select-Object -First 6 | ForEach-Object { "$($_.Name) $($_.Count)" }
    $turns = @(if (Test-Path "$home2/agents.log") { Select-String -Path "$home2/agents.log" -Pattern '· turn end' }).Count
    $starts = @(if (Test-Path "$home2/agents.log") { Select-String -Path "$home2/agents.log" -Pattern '· process start' }).Count
    $m = { param($sel) if ($samples) { [math]::Round(($samples | Measure-Object -Property $sel -Maximum).Maximum) } }
    $rows += [pscustomobject]@{
        agents = $n; minutes = [math]::Round($run, 1); 'machine before' = $before; 'agent starts' = $starts; 'turn ends' = $turns
        'git starts' = $git.Count; 'git by command' = ($gitBy -join ', ')
        'running-agents.json' = $w.running; 'was-running.json' = $w.wasrunning; 'usage.json' = $w.usage; 'agent.json saves' = $w.agentjson
        'session copies' = $w.copies; 'copied KB' = [math]::Round($copyBytes / 1KB); 'watcher overflows' = $lost.Value
        'Darg WS max MB' = (& $m ws); 'Darg private max MB' = (& $m priv); 'threads max' = (& $m threads); 'handles max' = (& $m handles); 'child processes max' = (& $m kids)
        'WS at start MB' = $(if ($samples) { [math]::Round($samples[0].ws) })
    }
}
$rows | Format-List | Out-String -Width 200 | Tee-Object -FilePath (Join-Path $Out 'summary.txt')
$rows | ConvertTo-Json | Set-Content (Join-Path $Out 'summary.json')
