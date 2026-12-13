# WOR-0487: recount the hits per rule from an analyzer sweep (tools/perf/analyzer-trial.ps1 -Trial <t> -Runs 1 for stylecop,
# meziantou, sonar, roslynator, idisposable, net-all; it writes .shots/analyzer-trials/<trial>-<project>.diag.txt) and set them
# beside the decisions in src/analyzer-rules.tsv. Prints a line per differing rule; -Write rewrites the counts in the list.
param([switch]$Write)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$list = Join-Path $repo 'src/analyzer-rules.tsv'
$counts = @{}   # rule -> @{ Core; Desktop }, the highest of the packs that report it (CA rules fire in more than one)
foreach ($pack in 'stylecop', 'meziantou', 'sonar', 'roslynator', 'idisposable', 'net-all') {
    $now = @{}
    foreach ($proj in 'Core', 'Desktop') {
        $f = Join-Path $repo ".shots/analyzer-trials/$pack-$proj.diag.txt"
        if (-not (Test-Path -LiteralPath $f)) { throw "no ${f}: run the sweep first" }
        foreach ($l in Get-Content -LiteralPath $f) {
            if ($l -match '\): (warning|error) (?<r>[A-Za-z]+\d+):' -and $Matches.r -notmatch '^(CS|AVLN|RS0030)') {
                if (-not $now.ContainsKey($Matches.r)) { $now[$Matches.r] = @{ Core = 0; Desktop = 0 } }
                $now[$Matches.r][$proj]++
            }
        }
    }
    foreach ($r in $now.Keys) { if (-not $counts.ContainsKey($r) -or ($now[$r].Core + $now[$r].Desktop) -gt ($counts[$r].Core + $counts[$r].Desktop)) { $counts[$r] = $now[$r] } }
}
$out = @(); $diff = 0
foreach ($l in Get-Content -LiteralPath $list) {
    $c = $l -split "`t"
    if ($l -like '#*' -or $c.Count -ne 7 -or $c[0] -eq 'rule') { $out += $l; continue }
    $n = $counts[$c[0]]
    if (-not $n) { Write-Host "$($c[0]): no hits now (list says $($c[5]))"; $diff++; $out += $l; continue }
    if ("$($n.Core)" -ne $c[3] -or "$($n.Desktop)" -ne $c[4]) { Write-Host "$($c[0]): $($n.Core)/$($n.Desktop) now, list says $($c[3])/$($c[4])"; $diff++ }
    $c[3] = $n.Core; $c[4] = $n.Desktop; $c[5] = $n.Core + $n.Desktop
    $out += ($c -join "`t")
}
foreach ($r in $counts.Keys | Where-Object { $r = $_; -not ($out | Where-Object { $_ -like "$r`t*" }) }) { Write-Host "$r fires ($($counts[$r].Core)/$($counts[$r].Desktop)) and has no decision in the list"; $diff++ }
if ($Write) { Set-Content -LiteralPath $list -Value $out -Encoding utf8; Write-Host "counts written" } else { Write-Host "$diff difference(s)" }
