# Live check of WOR-0628: Darg starts no visible console window. Runs a debug build on a throwaway instance (.shots/cw-home,
# a git repo with a fake claude, tools/perf/fake_claude.py), lists the visible console windows on the desktop before and
# after each of a sync, a git call and an agent start, and fails if one is new. The static counterpart is
# WindowlessProcessStartTests (every ProcessStartInfo in src). A console window is a visible top-level window of class
# ConsoleWindowClass, PseudoConsoleWindow (what a new console is when Windows Terminal is the default terminal), or\n# CASCADIA_HOSTING_WINDOW_CLASS, or a window owned by conhost.exe. The detector is proved first: a visible cmd.exe is started\n# and must show up as new, or the check fails as blind rather than passing on nothing.
#   dotnet build; pwsh -File tools/console-windows.ps1
param([int]$Settle = 4)
$ErrorActionPreference = 'Stop'
$wt = (Resolve-Path "$PSScriptRoot/..").Path
$exe = "$wt/src/Darg.Desktop/bin/Debug/net10.0-windows10.0.19041.0/Darg.Desktop.exe"
$home2 = "$wt/.shots/cw-home"
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $home2
New-Item -ItemType Directory -Force "$home2/proj/tasks/Main/items", "$home2/proj/repo" | Out-Null
git -C "$home2/proj/repo" init -q
git -C "$home2/proj/repo" -c user.name=t -c user.email=t@t commit -q --allow-empty -m init
$r = $home2.Replace('\', '/')
@"
{ "name": "cw", "projects": [ { "id": "cw", "name": "Cw", "color": "#e07ab8",
  "boards": "$r/proj/tasks", "repos": [ "$r/proj/repo" ], "features": [] } ] }
"@ | Set-Content -LiteralPath "$home2/instance.json" -Encoding utf8
Set-Content -LiteralPath "$home2/claude.cmd" -Value "@python `"$wt/tools/perf/fake_claude.py`" %*" -Encoding ascii
'{"columns":[],"prefix":"CW","nextId":1,"version":1,"order":{}}' | Set-Content -LiteralPath "$home2/proj/tasks/Main/board.json" -Encoding utf8

Add-Type @'
using System; using System.Collections.Generic; using System.Text; using System.Runtime.InteropServices;
public static class Wins {
    delegate bool Cb(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(Cb cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static List<string[]> All() {
        var l = new List<string[]>();
        EnumWindows((h, _) => {
            if (!IsWindowVisible(h)) return true;
            var s = new StringBuilder(256); GetClassName(h, s, 256);
            uint pid; GetWindowThreadProcessId(h, out pid);
            l.Add(new[] { h.ToInt64().ToString(), s.ToString(), pid.ToString() });
            return true;
        }, IntPtr.Zero);
        return l;
    }
}
'@
function Consoles {
    @([Wins]::All() | Where-Object {
        $_[1] -in 'ConsoleWindowClass', 'PseudoConsoleWindow', 'CASCADIA_HOSTING_WINDOW_CLASS' -or
        (Get-Process -Id ([int]$_[2]) -ErrorAction SilentlyContinue).ProcessName -eq 'conhost'
    } | ForEach-Object { "$($_[0]) $($_[1]) pid $($_[2]) $((Get-Process -Id ([int]$_[2]) -ErrorAction SilentlyContinue).ProcessName)" })
}
$fails = 0
function Step($what, [scriptblock]$do) {
    $before = Consoles
    & $do | Out-Null
    # a console window can appear a moment after the start, so look over a few seconds, not once
    $seen = @()
    for ($i = 0; $i -lt 6; $i++) { Start-Sleep -Milliseconds 500; $seen += Consoles | Where-Object { $_ -notin $before } }
    $new = @($seen | Sort-Object -Unique)
    if ($new.Count -eq 0) { "  ok    $what  (console windows before: $($before.Count), new: none)" }
    else { "  FAIL  $what  new console windows: $($new -join '; ')"; $script:fails++ }
}
$b = Consoles
$c = Start-Process cmd.exe -ArgumentList '/k' -PassThru -WindowStyle Normal
Start-Sleep -Seconds 2
$sees = @(Consoles | Where-Object { $_ -notin $b }).Count -gt 0
Stop-Process -Id $c.Id -Force
if (-not $sees) { 'FAILED: the detector did not see a visible cmd.exe window, so a pass would mean nothing (no desktop to look at?)'; exit 2 }
'Detector sees a visible console window: yes'
function Api($d, $name, $body) {
    (Invoke-WebRequest -Method Post -Uri "http://localhost:$($d.Port)/api/$($d.Token)/$name" -ContentType 'application/json' -Body ($body | ConvertTo-Json)).Content
}

$p = $null
try {
    $env:DARG_HOME = $home2; $env:DARG_SECTION = 'Board'; $env:CLAUDE_PATH = "$home2/claude.cmd"
    $env:FAKE_SECONDS = '20'; $env:FAKE_RATE = '0.2'; $env:FAKE_RESULT = '200'; $env:FAKE_TOUCH = '0'
    $p = Start-Process -FilePath $exe -WindowStyle Normal -PassThru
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
    if (-not $port) { throw 'no API port' }
    Start-Sleep -Seconds $Settle
    $d = @{ Port = $port; Token = (Get-Content -Raw "$home2/artifact-token").Trim() }
    "Console windows on the desktop now: $((Consoles).Count)"
    Step 'a sync (sync-now)' { Api $d 'sync-now' @{ project = 'cw'; confirm = $true } }
    Step 'a git call (leaving-check reads the repo with git)' { Api $d 'leaving-check' @{ project = 'cw' } }
    Step 'an agent start (start-agent, fake claude)' { Api $d 'start-agent' @{ project = 'cw'; prompt = 'look at the code' } }
}
finally {
    if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force }
}
if ($fails) { "FAILED: $fails step(s) opened a console window"; exit 1 }
'No new console window in any step.'
