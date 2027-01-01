# verify.ps1: the verify-darg skill's end-to-end run. Builds a debug Darg, proves the exe is fresh,
# launches it on a throwaway instance, moves a card through the API, saves screenshots, cleans up.
#   pwsh -File .claude/skills/verify-darg/verify.ps1 [-Out <folder>] [-Section Board] [-KeepOpen] [-NoBuild]
# Run it from the checkout you want to check (a card's worktree, say), not from another one: it builds and
# launches THAT checkout's exe. Prints one line per step, "PASS"/"FAIL" at the end, and exits 1 on a FAIL.
param(
    [string]$Out,
    [string]$Section = 'Board',
    [switch]$KeepOpen,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$root = "$(& git -C $PSScriptRoot rev-parse --show-toplevel)".Trim()
if (-not $Out) { $Out = Join-Path $root (".shots/verify-" + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$Out = [IO.Path]::GetFullPath($Out)
New-Item -ItemType Directory -Force $Out | Out-Null
$log = Join-Path $Out 'verify.log'
function Say($m) { $line = "[{0:HH:mm:ss}] {1}" -f (Get-Date), $m; Write-Host $line; Add-Content -LiteralPath $log $line }
$script:failed = @()
function Check($ok, $what) { if ($ok) { Say "PASS  $what" } else { Say "FAIL  $what"; $script:failed += $what } }
if (-not $env:NUGET_PACKAGES) { $env:NUGET_PACKAGES = 'D:/nuget/packages' }

# ---- Doctor: is this the right, fresh build? ----
Say "== Doctor: $root"
$head = "$(& git -C $root rev-parse --short HEAD)".Trim()
$branch = "$(& git -C $root branch --show-current)".Trim()  # empty on a detached HEAD, which is what a QA worktree is
if (-not $branch) { $branch = "(detached)" }
Say "checkout: branch $branch at $head"
$dirty = @(& git -C $root status --short --untracked-files=no)
Say ("uncommitted changes to tracked files: {0}" -f $dirty.Count)
$proj = Join-Path $root 'src/Darg.Desktop/Darg.Desktop.csproj'
if (-not $NoBuild) {
    Say "dotnet build (debug) ..."
    $b = & dotnet build $proj --nologo -v q 2>&1
    $b | Select-Object -Last 3 | ForEach-Object { Say "  $_" }
    Check ($LASTEXITCODE -eq 0) 'dotnet build succeeded'
    if ($LASTEXITCODE -ne 0) { Say 'FAIL (build)'; exit 1 }
}
$bin = Join-Path $root 'src/Darg.Desktop/bin/Debug/net10.0-windows10.0.19041.0'
$exe = Join-Path $bin 'Darg.Desktop.exe'
Check (Test-Path -LiteralPath $exe) "exe exists: $exe"
# `dotnet test` rebuilds only Core and the tests, never the app: so the exe must be newer than every source file it is built from.
$newest = Get-ChildItem (Join-Path $root 'src/Darg.Desktop'), (Join-Path $root 'src/Darg.Core') -Recurse -Include *.cs, *.axaml, *.csproj -File |
    Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$dll = Join-Path $bin 'Darg.Desktop.dll'
$built = (Get-Item -LiteralPath $dll).LastWriteTime
Say "newest source: $($newest.Name) at $($newest.LastWriteTime.ToString('s')); Darg.Desktop.dll built at $($built.ToString('s'))"
Check ($built -ge $newest.LastWriteTime.AddSeconds(-2)) 'the build is newer than every source file (fresh)'
$coreDll = Join-Path $bin 'Darg.Core.dll'
Check ((Get-Item -LiteralPath $coreDll).LastWriteTime -ge $newest.LastWriteTime.AddSeconds(-2) -or $newest.FullName -like '*Darg.Desktop*') 'Darg.Core.dll is not older than Core sources'
Set-Content -LiteralPath (Join-Path $Out 'build-stamp.txt') "checkout=$root`nbranch=$branch`ncommit=$head`ndll=$dll`nbuilt=$($built.ToString('s'))"

# ---- a throwaway instance: one project, one board, one card ----
Say '== Throwaway instance'
$home_ = Join-Path $Out 'home'
$repo = Join-Path $Out 'proj/repo'
$tasks = Join-Path $Out 'proj/tasks'
$board = Join-Path $tasks 'Main'
New-Item -ItemType Directory -Force $home_, $repo, (Join-Path $board 'items') | Out-Null
& git -C $repo init -q 2>&1 | Out-Null
Set-Content -LiteralPath (Join-Path $repo 'README.md') 'verify-darg throwaway repo'
$boardJson = [ordered]@{
    columns = @(@{ id = 'c1'; name = 'To Do' }, @{ id = 'c2'; name = 'In Progress' }, @{ id = 'c3'; name = 'QA' }, @{ id = 'c4'; name = 'For Human Attention' }, @{ id = 'c5'; name = 'Done' })
    prefix = 'V'; version = 1; nextId = 3
    order = [ordered]@{ backlog = @(); c1 = @('V-0001', 'V-0002'); c2 = @(); c3 = @(); c4 = @(); c5 = @() }
}
$boardJson | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $board 'board.json')
foreach ($c in @(@('V-0001', 'Move me to In Progress'), @('V-0002', 'Stay where you are'))) {
    @"
# $($c[0]): $($c[1])

- **Status:** To Do
- **Priority:**
- **Type:** Task
- **Labels:**
- **Rank:** a
- **Created:** $(Get-Date -Format 'yyyy-MM-dd')
- **Done:**

## Description

**What is wanted:** a card for verify-darg to move.
"@ | Set-Content -LiteralPath (Join-Path $board "items/$($c[0]) - $($c[1]).md")
}
@{
    name = 'verify'; remotePort = 0; remoteLoopback = $true
    projects = @(@{ id = 'verify'; name = 'Verify'; color = '#7ab8e0'; boards = ($tasks -replace '\\', '/'); repos = @($repo -replace '\\', '/'); docs = ($repo -replace '\\', '/'); defaultFlow = 'none' })
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $home_ 'instance.json')
Say "instance at $home_ (DARG_HOME), board at $board"

# ---- Launch ----
Say '== Launch'
$fake = Join-Path $root 'tools/perf/fake_claude.py'
$shim = Join-Path $Out 'claude.cmd'
Set-Content -LiteralPath $shim "@python `"$fake`" %*"
$saved = @{}
foreach ($k in 'DARG_HOME', 'DARG_SECTION', 'CLAUDE_PATH', 'FAKE_SECONDS') { $saved[$k] = [Environment]::GetEnvironmentVariable($k) }
$env:DARG_HOME = $home_; $env:DARG_SECTION = $Section; $env:CLAUDE_PATH = $shim; $env:FAKE_SECONDS = '1'
try { $app = Start-Process -FilePath $exe -WindowStyle Normal -PassThru } finally { foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) } }
Say "started pid $($app.Id)"
try {
    $deadline = (Get-Date).AddSeconds(240)  # a cold first start took 48 s to write its first log line
    while ((Get-Date) -lt $deadline -and -not $app.HasExited) { $app.Refresh(); if ($app.MainWindowHandle -ne [IntPtr]::Zero) { break }; Start-Sleep -Milliseconds 500 }
    Check (-not $app.HasExited -and $app.MainWindowHandle -ne [IntPtr]::Zero) 'the app is running with a window'
    if ($app.HasExited) { Say "exit code $($app.ExitCode); see $home_\exits.log and crash.log"; throw 'app exited' }
    # Darg's own start time must be after the build: proves the process is the fresh exe, not an older copy
    Check ($app.StartTime -gt $built) 'the running process started after the build'
    Check ((Get-Process -Id $app.Id).Path -eq $exe) 'the running process is this checkout''s exe'
    Start-Sleep -Seconds 4

    # ---- Drive: the API ----
    Say '== Drive'
    $tokenFile = Join-Path $home_ 'artifact-token'
    $deadline = (Get-Date).AddSeconds(30)
    while (-not (Test-Path -LiteralPath $tokenFile) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    $token = (Get-Content -LiteralPath $tokenFile -Raw).Trim()
    # The API is an HttpListener, which Windows lists under the system process, not ours: so probe every listening port
    # with THIS instance's token (another Darg on the machine holds 47817 but has a different token, so it refuses).
    $api = $null; $ports = @(); $deadline = (Get-Date).AddSeconds(90)
    while (-not $api -and (Get-Date) -lt $deadline) {
        $ports = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -ge 1024 -and $_.LocalAddress -in '127.0.0.1', '::1', '0.0.0.0', '::' } | Select-Object -ExpandProperty LocalPort -Unique | Sort-Object { if ($_ -ge 47817 -and $_ -lt 47830) { 0 } else { 1 } }, { $_ })
        foreach ($p in $ports) { try { $null = Invoke-RestMethod "http://localhost:$p/api/$token" -TimeoutSec 2; $api = "http://localhost:$p/api/$token"; break } catch { } }
        if (-not $api) { Start-Sleep -Seconds 2 }
    }
    Check ($null -ne $api) "the Darg API answers on one of this process's ports (port $(if ($api) { ($api -split '/')[2] }))"
    if (-not $api) { throw 'no API' }
    function Call($cmd, $body) { Invoke-RestMethod "$api/$cmd" -Method Post -ContentType 'application/json' -Body ($body | ConvertTo-Json -Depth 6) -TimeoutSec 30 }
    $cardFile = Get-ChildItem (Join-Path $board 'items') -Filter 'V-0001*' | Select-Object -First 1
    $before = Get-Content -LiteralPath $cardFile.FullName -Raw
    Check ($before -match '\*\*Status:\*\* To Do') 'V-0001 starts in To Do (card file)'
    & pwsh -NoProfile -File (Join-Path $root 'tools/shot.ps1') -ProcessId $app.Id -Out (Join-Path $Out '1-before.png') | Out-Null
    Check (Test-Path (Join-Path $Out '1-before.png')) 'screenshot before the move: 1-before.png'
    $r = Call 'move-card' @{ project = 'verify'; card = 'V-0001'; column = 'In Progress' }
    Say ("move-card answered: " + ($r | ConvertTo-Json -Compress -Depth 4))
    Start-Sleep -Seconds 2
    $cards = Call 'cards' @{ project = 'verify' }
    $mine = ($cards | ConvertTo-Json -Depth 8 -Compress)
    Say "cards: $mine"
    $after = Get-Content -LiteralPath (Get-ChildItem (Join-Path $board 'items') -Filter 'V-0001*' | Select-Object -First 1).FullName -Raw
    Check ($after -match '\*\*Status:\*\* In Progress') 'V-0001 is In Progress in its card file after move-card'
    $other = Get-Content -LiteralPath (Get-ChildItem (Join-Path $board 'items') -Filter 'V-0002*' | Select-Object -First 1).FullName -Raw
    Check ($other -match '\*\*Status:\*\* To Do') 'V-0002 was left alone'

    # ---- Evidence ----
    Say '== Evidence'
    & pwsh -NoProfile -File (Join-Path $root 'tools/shot.ps1') -ProcessId $app.Id -Out (Join-Path $Out '2-after.png') | Out-Null
    Check ((Test-Path (Join-Path $Out '2-after.png')) -and ((Get-Item (Join-Path $Out '2-after.png')).Length -gt 5000)) 'screenshot after the move: 2-after.png'
    foreach ($l in 'crash.log', 'exits.log', 'stalls.log') { $f = Join-Path $home_ $l; Say ("{0}: {1}" -f $l, $(if (Test-Path -LiteralPath $f) { (Get-Item -LiteralPath $f).Length.ToString() + ' bytes' } else { 'none' })) }
    Check (-not (Test-Path (Join-Path $home_ 'crash.log'))) 'no crash.log in the instance'
}
catch { Say "ERROR: $($_.Exception.Message)"; $script:failed += "error: $($_.Exception.Message)" }
finally {
    # ---- Cleanup ----
    Say '== Cleanup'
    if ($KeepOpen) { Say "left running (pid $($app.Id)); close it yourself" }
    elseif (-not $app.HasExited) { $null = $app.CloseMainWindow(); if (-not $app.WaitForExit(8000)) { Stop-Process -Id $app.Id -Force }; Say 'app closed' }
}
if ($script:failed.Count -eq 0) { Say "PASS: all checks; evidence in $Out"; exit 0 }
Say ("FAIL: {0}" -f ($script:failed -join '; ')); exit 1



