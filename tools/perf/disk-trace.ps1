# Names the processes behind a slow D: (WOR-0502, follow-up of WOR-0475). Needs an elevated shell: an ETW kernel trace
# (process, thread, disk I/O, file I/O) is the only thing that can split a freeze every process is held by, since a
# per-process counter cannot be read from inside it. It changes no setting; it writes an .etl and a summary to -Out.
#   pwsh -NoProfile -File tools/perf/disk-trace.ps1 -Out D:\trace -Seconds 40
# While it traces it runs the Wait-Disk probe (20 small write-through files) on the repo's drive every few seconds, so
# each slow probe is a time window in the trace; the summary then counts, per process, the file operations and disk
# transfers inside the slow windows against the fast ones, and the seconds each disk transfer took (latency).
param([string]$Out = (Join-Path $env:TEMP 'disk-trace'), [int]$Seconds = 40, [string]$Drive = 'D:',
      [string]$ProbeRoot = (Join-Path (Split-Path (Split-Path $PSScriptRoot)) '.shots'),
      [int]$WaitMinutes = 0, [double]$SlowSeconds = 2)
$ErrorActionPreference = 'Stop'
$admin = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $admin.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'disk-trace.ps1 needs an elevated shell (an ETW kernel trace is admin only)' }
[void](New-Item -ItemType Directory -Force $Out)
function Measure-Probe($dir) {
    $start = Get-Date; $sw = [Diagnostics.Stopwatch]::StartNew()
    1..20 | ForEach-Object {
        $f = [IO.FileStream]::new("$dir/p$_", [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None, 4096, [IO.FileOptions]::WriteThrough)
        try { $f.Write([byte[]]::new(2000), 0, 2000) } finally { $f.Dispose() }
    }
    1..20 | ForEach-Object { [IO.File]::Delete("$dir/p$_") }
    [pscustomobject]@{ Start = $start.ToString('o'); Seconds = [math]::Round($sw.Elapsed.TotalSeconds, 2) }
}
$dir = Join-Path $ProbeRoot 'trace-probe'
[void](New-Item -ItemType Directory -Force $dir)
if ($WaitMinutes -gt 0) {
    $give = (Get-Date).AddMinutes($WaitMinutes)
    do {
        if ((Get-Date) -gt $give) { [IO.Directory]::Delete($dir, $true); throw "no probe read $SlowSeconds s or more in $WaitMinutes minutes; nothing traced" }
        $p = Measure-Probe $dir; Start-Sleep -Seconds 1
    } while ($p.Seconds -lt $SlowSeconds)
    "slow probe $($p.Seconds) s at $($p.Start): tracing now"
}
$etl = Join-Path $Out 'disk.etl'
Remove-Item -LiteralPath $etl -ErrorAction SilentlyContinue
& wpr -cancel 2>&1 | Out-Null
& wpr -start DiskIO -filemode | Out-Null
if ($LASTEXITCODE) { throw 'wpr -start failed' }
$probes = @()
try {
    $end = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $end) {
        $probes += Measure-Probe $dir
        Start-Sleep -Seconds 2
    }
} finally {
    & wpr -stop $etl -skipPdbGen | Out-Null
    try { [IO.Directory]::Delete($dir, $true) } catch { }
}
$probes | Export-Csv (Join-Path $Out 'probes.csv')
$probes | ForEach-Object { '{0:HH:mm:ss.fff} probe {1} s' -f [datetime]$_.Start, $_.Seconds } | Tee-Object (Join-Path $Out 'summary.txt')
& tracerpt $etl -of CSV -o (Join-Path $env:TEMP 'disk-trace-events.csv') -summary (Join-Path $Out 'tracerpt-summary.txt') -y | Out-Null
"etl: $etl ($([math]::Round((Get-Item $etl).Length / 1MB)) MB); events.csv written; run tools/perf/disk-trace-summary.ps1 -Out $Out"



