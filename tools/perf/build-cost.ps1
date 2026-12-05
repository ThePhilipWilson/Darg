# What an agent's own build or test run costs the machine (WOR-0299): runs one command and samples it and everything
# it starts (dotnet, MSBuild nodes, the compiler server, test hosts, the app under test, python for fake claude) every
# 250 ms, then reports: peak processes, peak private bytes and working set of that tree, CPU seconds of every process
# it started (read from handles held open, so a short-lived one still counts), the process names by peak count, and
# the machine's committed memory at the start, its peak and the rise. The commit rise includes whatever else the
# machine did meanwhile (other agents), so on a busy machine read the tree's own numbers.
#   pwsh -NoProfile -File tools/perf/build-cost.ps1 -Name build -Command 'dotnet build Darg.sln -v quiet -nologo'
#   pwsh -NoProfile -File tools/perf/build-cost.ps1 -Name unit  -Command 'pwsh -NoProfile -File tools/test.ps1 -Unit'
# Writes .shots/build-cost/<name>.json and prints one line. Findings: docs/agent-build-cost.md.
param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Command, [string]$Cwd, [int]$SampleMs = 250)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot/../..").Path
if (-not $Cwd) { $Cwd = $repo }
$out = Join-Path $repo '.shots/build-cost'
New-Item -ItemType Directory -Force $out | Out-Null
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Snap2 {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PE { public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint f, uint p);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr h, ref PE e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr h, ref PE e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    public static Dictionary<int, Tuple<int, string>> All() {
        var d = new Dictionary<int, Tuple<int, string>>();
        var h = CreateToolhelp32Snapshot(2, 0);
        var e = new PE { dwSize = (uint)Marshal.SizeOf(typeof(PE)) };
        if (Process32FirstW(h, ref e)) do { d[(int)e.th32ProcessID] = Tuple.Create((int)e.th32ParentProcessID, e.szExeFile); } while (Process32NextW(h, ref e));
        CloseHandle(h);
        return d;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PI { public uint cb; public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize; public uint HandleCount, ProcessCount, ThreadCount; }
    [DllImport("psapi.dll")] static extern bool GetPerformanceInfo(out PI i, uint cb);
    // committed bytes and the limit, in bytes
    public static long[] Commit() { PI i; GetPerformanceInfo(out i, (uint)Marshal.SizeOf(typeof(PI))); long ps = (long)i.PageSize; return new long[] { (long)i.CommitTotal * ps, (long)i.CommitLimit * ps }; }
}
'@
$sh = Start-Process pwsh -ArgumentList @('-NoProfile', '-Command', $Command) -WorkingDirectory $Cwd -NoNewWindow -PassThru `
    -RedirectStandardOutput (Join-Path $out "$Name.out") -RedirectStandardError (Join-Path $out "$Name.err")
$null = $sh.Handle
$seen = @{}; $peakProcs = 0; $peakPriv = 0L; $peakWs = 0L; $peakCommit = 0L; $peakByName = @{}
$c0 = [Snap2]::Commit(); $startCommit = $c0[0]; $limit = $c0[1]
$t0 = Get-Date
while ($true) {
    $all = [Snap2]::All()
    $set = [System.Collections.Generic.HashSet[int]]::new(); [void]$set.Add($sh.Id)
    $grew = $true
    while ($grew) {
        $grew = $false
        foreach ($kv in $all.GetEnumerator()) {
            if (-not $set.Contains($kv.Value.Item1) -or $set.Contains($kv.Key)) { continue }
            # a recycled parent id makes strangers look like children: a real child started after its parent
            $ok = $true
            try { $c = [Diagnostics.Process]::GetProcessById($kv.Key); $pp = if ($seen.ContainsKey($kv.Value.Item1)) { $seen[$kv.Value.Item1].P } else { [Diagnostics.Process]::GetProcessById($kv.Value.Item1) }; $ok = $c.StartTime -ge $pp.StartTime } catch { $ok = $false }
            if ($ok) { [void]$set.Add($kv.Key); $grew = $true }
        }
    }
    $priv = 0L; $ws = 0L; $names = @{}
    foreach ($id in $set) {
        if (-not $all.ContainsKey($id)) { continue }
        if (-not $seen.ContainsKey($id)) { try { $p = [Diagnostics.Process]::GetProcessById($id); $null = $p.Handle; $seen[$id] = @{ P = $p; Name = $all[$id].Item2 } } catch { continue } }
        try { $p = $seen[$id].P; $p.Refresh(); $priv += $p.PrivateMemorySize64; $ws += $p.WorkingSet64; $names[$seen[$id].Name] = 1 + [int]$names[$seen[$id].Name] } catch { }
    }
    $n = ($names.Values | Measure-Object -Sum).Sum
    if ($n -gt $peakProcs) { $peakProcs = $n }; if ($priv -gt $peakPriv) { $peakPriv = $priv }; if ($ws -gt $peakWs) { $peakWs = $ws }
    foreach ($k in $names.Keys) { if ($names[$k] -gt [int]$peakByName[$k]) { $peakByName[$k] = $names[$k] } }
    $cm = [Snap2]::Commit()[0]; if ($cm -gt $peakCommit) { $peakCommit = $cm }
    if ($sh.HasExited) { break }
    Start-Sleep -Milliseconds $SampleMs
}
$secs = ((Get-Date) - $t0).TotalSeconds
$cpu = 0.0; $cpuBy = @{}
foreach ($s in $seen.Values) { try { $t = $s.P.TotalProcessorTime.TotalSeconds; $cpu += $t; $cpuBy[$s.Name] = $t + [double]$cpuBy[$s.Name] } catch { } }
$r = [ordered]@{
    name = $Name; command = $Command; exit = $sh.ExitCode; wallSeconds = [math]::Round($secs, 1); cpuSeconds = [math]::Round($cpu, 1)
    cpuCores = [math]::Round($cpu / $secs, 2); processesStarted = $seen.Count; peakProcesses = $peakProcs
    peakPrivateMB = [math]::Round($peakPriv / 1MB); peakWorkingSetMB = [math]::Round($peakWs / 1MB)
    commitStartMB = [math]::Round($startCommit / 1MB); commitPeakMB = [math]::Round($peakCommit / 1MB); commitLimitMB = [math]::Round($limit / 1MB)
    peakByName = ($peakByName.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 8 | ForEach-Object { "$($_.Key) x$($_.Value)" }) -join ', '
    cpuByName = ($cpuBy.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 6 | ForEach-Object { "{0} {1:N1}s" -f $_.Key, $_.Value }) -join ', '
}
$r | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out "$Name.json") -Encoding utf8
$r.GetEnumerator() | ForEach-Object { "{0,-18} {1}" -f $_.Key, $_.Value }
