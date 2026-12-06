# What an idle Darg costs (WOR-0333): starts the debug build on a throwaway instance (.shots/idle-home, one project
# with a copy of this repo's boards), window shown, no agents and nothing asked of it (no API calls while it measures,
# unlike scale.ps1 -Counts 0, which polls the agents list every second), lets it settle, then measures its CPU over a
# minute from the process's own processor time and prints that beside perf.log's lines for the same minute.
#   pwsh -NoProfile -File tools/perf/idle.ps1                       # 30 s to settle, 60 s measured, the Board section
#   pwsh -NoProfile -File tools/perf/idle.ps1 -Section Agents -Seconds 120
#   pwsh -NoProfile -File tools/perf/idle.ps1 -RealClaude      # Fettle's spare session a real claude, as in real use (nothing is sent to it)
# Build first (dotnet build). Exits 1 when the minute's average is at or over -Limit cores (0.05, the card's bar).
param([int]$Settle = 30, [int]$Seconds = 60, [string]$Section = 'Board', [double]$Limit = 0.05, [switch]$RealClaude,
      [string]$Board = "$(Split-Path (git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir))/.darg/tasks")
$ErrorActionPreference = 'Stop'
$wt = (Resolve-Path "$PSScriptRoot/../..").Path
$exe = "$wt/src/Darg.Desktop/bin/Debug/net10.0-windows10.0.19041.0/Darg.Desktop.exe"
$home2 = "$wt/.shots/idle-home"
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $home2
New-Item -ItemType Directory -Force "$home2/proj/repo", "$home2/synced" | Out-Null
git -C "$home2/proj/repo" init -q
$r = $home2.Replace('\', '/')
@"
{ "name": "idle", "projects": [ { "id": "perf", "name": "Perf", "color": "#e07ab8",
  "boards": "$r/proj/tasks", "repos": [ "$r/proj/repo" ], "features": [] } ] }
"@ | Set-Content -LiteralPath "$home2/instance.json" -Encoding utf8
'{ "memoryHoldPercent": 0 }' | Set-Content -LiteralPath "$home2/synced/settings.json" -Encoding utf8
# Fettle's spare session is fake_claude.py unless -RealClaude (then the claude on PATH, as Darg finds it)
Set-Content -LiteralPath "$home2/claude.cmd" -Value "@python `"$PSScriptRoot/fake_claude.py`" %*" -Encoding ascii
if (Test-Path -LiteralPath $Board) { Copy-Item -Recurse -Force -LiteralPath $Board -Destination "$home2/proj/tasks" }

Get-ChildItem Env: | Where-Object Name -like 'DARG_*' | ForEach-Object { Remove-Item "Env:\$($_.Name)" }
$env:DARG_HOME = $home2; $env:DARG_SECTION = $Section; $env:DARG_PERF_SECONDS = '5'
if (-not $RealClaude) { $env:CLAUDE_PATH = "$home2/claude.cmd" } else { Remove-Item Env:\CLAUDE_PATH -ErrorAction SilentlyContinue }
$p = Start-Process -FilePath $exe -WindowStyle Normal -PassThru
try {
    Start-Sleep -Seconds $Settle
    if ($p.HasExited) { throw "Darg ended (exit $($p.ExitCode)); see $home2/crash.log" }
    $p.Refresh(); $cpu0 = $p.TotalProcessorTime.TotalSeconds; $t0 = Get-Date
    Start-Sleep -Seconds $Seconds
    $p.Refresh(); $cpu1 = $p.TotalProcessorTime.TotalSeconds; $t1 = Get-Date
    $cores = ($cpu1 - $cpu0) / ($t1 - $t0).TotalSeconds
    Get-Content -LiteralPath "$home2/perf.log" | Where-Object { $_ -match '^(\S+ \S+) perf' -and [datetime]$Matches[1] -gt $t0 } |
        ForEach-Object { $_ -replace '^(\S+ \S+ perf 5 s · CPU [0-9.]+ cores).*?UI ([^·]*)·?', '$1 · UI $2·' }
    '{0:0.000} cores over {1:0} s idle ({2:0.00} s of CPU)' -f $cores, ($t1 - $t0).TotalSeconds, ($cpu1 - $cpu0)
} finally {
    if (-not $p.HasExited) { $null = $p.CloseMainWindow(); if (-not $p.WaitForExit(15000)) { $p.Kill($true) } }
}
if ($cores -ge $Limit) { exit 1 }
