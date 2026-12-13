<#
 SEA-0001: build Darg.Core and Darg.Desktop with one analyzer set switched on, time each build, count warnings by rule.
 Nothing is changed in the repo's build: the analyzers come in through a props file outside the project folders
 (CustomBeforeMicrosoftCommonProps), chosen by -Trial. Output: .shots/analyzer-trials/<trial>.json and .log.

 pwsh -NoProfile -File tools/perf/analyzer-trial.ps1 -Trial banned [-Project Core|Desktop|Both]
#>
param(
  [Parameter(Mandatory)][string]$Trial,
  [ValidateSet('Core','Desktop','Both')][string]$Project = 'Both',
  [int]$Runs = 2   # timed compiles per project; the rule triage (WOR-0487) needs the diagnostics, not the times, so it passes 1
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
$out = Join-Path $root '.shots/analyzer-trials'
New-Item -ItemType Directory -Force $out | Out-Null
$props = Join-Path $PSScriptRoot "analyzer-trials/$Trial.props"
if ($Trial -ne 'baseline' -and -not (Test-Path -LiteralPath $props)) { throw "no $props" }
$env:NUGET_PACKAGES = 'D:\nuget\packages'
$result = [ordered]@{ trial = $Trial; builds = @() }

function Build($name, $csproj, $extra) {
  $log = Join-Path $out "$Trial-$name.log"
  $common = @('-c', 'Debug', '-nologo', '-p:TreatWarningsAsErrors=false') + $extra
  if ($Trial -ne 'baseline') { $common += "-p:CustomBeforeMicrosoftCommonProps=$props"; $common += "-p:TrialRoot=$root" }
  $restore = & dotnet restore $csproj ($common | Where-Object { $_ -like '-p:*' }) -v:q 2>&1 | Out-String   # restore is not timed
  if ($LASTEXITCODE -ne 0) { Write-Warning "restore failed: $restore" }
  $secs = @(); $text = ''
  foreach ($run in 1..$Runs) {                                  # two timed full compiles, the faster kept (other agents load the machine)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    # own compiler server off (a shared one other agents use stalled a build for 10 min), and a watchdog so a hang is a failed run, not a wait
    $psi = [Diagnostics.ProcessStartInfo]::new('dotnet'); $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.UseShellExecute = $false
    foreach ($a in (@('build', $csproj, '--no-incremental', '--no-restore', '-v:q', '-clp:NoSummary', '-p:ReportAnalyzer=true', '-p:UseSharedCompilation=false', '-nodeReuse:false') + $common)) { $psi.ArgumentList.Add($a) }
    $p = [Diagnostics.Process]::Start($psi)
    $outTask = $p.StandardOutput.ReadToEndAsync(); $errTask = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit(900000)) { $p.Kill($true); $text = 'TIMEOUT after 15 min' } else { $text = $outTask.Result + $errTask.Result }
    $global:LASTEXITCODE = $p.ExitCode
    $sw.Stop(); $secs += [math]::Round($sw.Elapsed.TotalSeconds, 1)
  }
  Set-Content -LiteralPath $log $text
  $lines = $text -split "`r?`n" | Where-Object { $_ -match '(warning|error) [A-Za-z]+\d+' } | Sort-Object -Unique
  # every distinct diagnostic line, for reading samples of a rule's hits (WOR-0487's triage)
  Set-Content -LiteralPath (Join-Path $out "$Trial-$name.diag.txt") ($lines | ForEach-Object { $_ -replace [regex]::Escape($root), '' })
  $byRule = @{}; $bySym = @{}; $byFile = @{}
  foreach ($l in $lines) {
    if ($l -match '(warning|error) ([A-Za-z]+\d+)') { $k = "$($Matches[1]) $($Matches[2])"; $byRule[$k] = 1 + [int]$byRule[$k] }
    if ($l -match "RS0030.*symbol '([^']+)'") { $bySym[$Matches[1]] = 1 + [int]$bySym[$Matches[1]] }
    if ($l -match '^(.*?)\(\d+,\d+\)') { $p = $Matches[1] -replace [regex]::Escape($root), ''; $byFile[$p] = 1 + [int]$byFile[$p] }
  }
  $result.builds += [ordered]@{ project = $name; seconds = ($secs | Measure-Object -Minimum).Minimum; runs = $secs; exit = $LASTEXITCODE
    total = $lines.Count
    byRule = @($byRule.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { [ordered]@{ rule = $_.Key; count = $_.Value } })
    bySymbol = @($bySym.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { [ordered]@{ symbol = $_.Key; count = $_.Value } })
    topFiles = @($byFile.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 12 | ForEach-Object { [ordered]@{ file = $_.Key; count = $_.Value } }) }
}
# Core first, then Desktop on top of the Core already built, so each time is that project's own
if ($Project -in 'Core','Both')    { Build 'Core'    (Join-Path $root 'src/Darg.Core/Darg.Core.csproj') @() }
if ($Project -in 'Desktop','Both') { Build 'Desktop' (Join-Path $root 'src/Darg.Desktop/Darg.Desktop.csproj') @('-p:BuildProjectReferences=false') }
$result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $out "$Trial.json")
foreach ($b in $result.builds) {
  "{0} {1}: {2}s (runs {3}), {4} diagnostics, exit {5}" -f $Trial, $b.project, $b.seconds, ($b.runs -join '/'), $b.total, $b.exit
  $b.byRule | Select-Object -First 25 | ForEach-Object { "   {0,6}  {1}" -f $_.count, $_.rule }
}


