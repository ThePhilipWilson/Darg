<#
.SYNOPSIS
  Counts the processes agents leave about (bash, grep, head, tail, conhost, CefViewWing and the rest of Git Bash's
  programs) and names each one's parent and cause, so a pile in Task Manager reads as live work or as a leak (WOR-0312).

.DESCRIPTION
  For every process of the names asked for, it walks up the live parents: the cause is the first ancestor it knows
  (an agent's Bash call under claude.exe, Claude Code itself, a dotnet build, StreamDock, a service). A Git Bash
  pipeline stage has no live parent (bash forks a copy that execs the program and that copy's process exits), so an
  orphan is matched to a live Bash call started within 3 s of it; one with no such call is reported as leaked, with its
  age and command line. Exit code 0 always; read the Leaked lines.

.EXAMPLE
  pwsh -NoProfile -File tools/perf/process-census.ps1
  pwsh -NoProfile -File tools/perf/process-census.ps1 -Names bash.exe,tail.exe -Detail
#>
param(
    [string[]]$Names = @('bash.exe', 'sh.exe', 'grep.exe', 'head.exe', 'tail.exe', 'sleep.exe', 'cat.exe', 'sed.exe',
                         'gawk.exe', 'tee.exe', 'conhost.exe', 'CefViewWing.exe'),
    [switch]$Detail
)
$ErrorActionPreference = 'Stop'

$all = @(Get-CimInstance Win32_Process)
$byId = @{}
foreach ($p in $all) { $byId[[uint32]$p.ProcessId] = $p }

# a parent id names the parent only if that process started before the child (ids are reused)
function Get-Parent($p) {
    $par = $byId[[uint32]$p.ParentProcessId]
    if ($par -and $par.CreationDate -le $p.CreationDate) { $par } else { $null }
}

function Get-Cause($p) {
    $chain = @()
    for ($q = Get-Parent $p; $q; $q = Get-Parent $q) {
        $chain += $q.Name
        switch -Regex ($q.Name) {
            '^claude\.exe$' {
                $host_ = (Get-Parent $q).Name
                $who = if ($host_ -eq 'Darg.Desktop.exe') { 'a Darg agent' } elseif ($host_) { "claude under $host_" } else { 'claude' }
                $via = if ($chain.Count -gt 1) { $chain[-2] } else { $p.Name }
                if ($via -eq 'bash.exe') { return "Bash call of $who" }
                if ($via -eq 'cmd.exe') { return "PowerShell call of $who" }
                if ($via -eq 'powershell.exe') { return "hook of $who" }
                return "Claude Code itself ($who)"
            }
            '^StreamDock\.exe$' { return 'StreamDock (its plugins)' }
            '^(dotnet|testhost|VBCSCompiler|MSBuild)\.exe$' { return 'a dotnet build or test run' }
            '^Darg\.Desktop\.exe$' { return 'Darg' }
            '^(services|svchost|wininit)\.exe$' { return "a service ($($chain[0]))" }
            '^explorer\.exe$' { return "started from Windows ($($chain[0]))" }
        }
    }
    if ($chain.Count -eq 0) { return $null } # no live parent at all
    return "under $($chain[-1])"
}

# Git Bash's own process table keeps the parent an exec'd program had (its cygwin pid survives the exec), with each
# process's Windows id: WINPID -> PPID, and cygwin PID -> WINPID
$msysPs = Join-Path ${env:ProgramFiles} 'Git\usr\bin\ps.exe'
$cygParentOf = @{}; $winOfCyg = @{}
if (Test-Path -LiteralPath $msysPs) {
    foreach ($line in @(& $msysPs -e 2>$null | Select-Object -Skip 1)) {
        $f = -split $line.TrimStart('SIOZ ')
        if ($f.Count -ge 4) { $cygParentOf[[uint32]$f[3]] = [uint32]$f[1]; $winOfCyg[[uint32]$f[0]] = [uint32]$f[3] }
    }
}

$rows = foreach ($p in $all | Where-Object { $Names -contains $_.Name }) {
    $cause = Get-Cause $p
    $leaked = $false
    if (-not $cause) {
        $cygParent = $cygParentOf[[uint32]$p.ProcessId]
        $winParent = if ($cygParent) { $winOfCyg[$cygParent] }
        $bash = if ($winParent) { $byId[$winParent] }
        if ($bash) {
            $up = Get-Cause $bash
            $cause = "stage of $(if ($up) { $up } else { 'an orphaned bash' }) (exec'd by bash, so no Windows parent)"
            $leaked = -not $up
        }
        else { $cause = 'leaked: its bash has gone'; $leaked = $true }
    }
    [pscustomobject]@{
        Name = $p.Name; Cause = $cause; Leaked = $leaked; Id = $p.ProcessId
        Age = [int]((Get-Date) - $p.CreationDate).TotalMinutes; Command = ($p.CommandLine -replace '\s+', ' ')
    }
}

$claudes = @($all | Where-Object Name -eq 'claude.exe').Count
"{0} claude.exe running ({1} under Darg)" -f $claudes, @($all | Where-Object { $_.Name -eq 'claude.exe' -and (Get-Parent $_).Name -eq 'Darg.Desktop.exe' }).Count
''
$rows | Group-Object Name | Sort-Object Count -Descending | ForEach-Object {
    "{0} {1}" -f $_.Count, $_.Name
    $_.Group | Group-Object Cause | Sort-Object Count -Descending | ForEach-Object { "    {0,3}  {1}" -f $_.Count, $_.Name }
}
$leaks = @($rows | Where-Object Leaked)
''
if ($leaks.Count -eq 0) { 'Leaked: none' }
else {
    "Leaked: $($leaks.Count)"
    $leaks | Sort-Object Age -Descending | ForEach-Object { "    {0} {1} {2} min old: {3}" -f $_.Id, $_.Name, $_.Age, ($_.Command.Substring(0, [math]::Min(140, $_.Command.Length))) }
}
if ($Detail) { ''; $rows | Sort-Object Name, Cause | Format-Table Name, Id, Age, Cause, Command -AutoSize | Out-String -Width 250 }
