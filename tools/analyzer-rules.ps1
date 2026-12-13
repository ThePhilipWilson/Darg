# WOR-0487: src/analyzer-rules.tsv is the one list of analyzer rules with a decision and a reason each. Rules decided off are
# set to none in the root .editorconfig, between the analyzer-rules-off markers. This checks the two agree and the list is well formed.
#   pwsh -File tools/analyzer-rules.ps1 -Check     fail on any difference
#   pwsh -File tools/analyzer-rules.ps1            rewrite the .editorconfig block from the list
param([switch]$Check)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$list = Join-Path $repo 'src/analyzer-rules.tsv'
$cfg = Join-Path $repo '.editorconfig'
$rows = @(Get-Content -LiteralPath $list | Where-Object { $_ -and $_ -notlike '#*' } | Select-Object -Skip 1 | ForEach-Object { $c = $_ -split "`t"; [pscustomobject]@{ rule = $c[0]; decision = $c[2]; reason = $c[6]; cols = $c.Count } })
$problems = @()
foreach ($r in $rows) {
    if ($r.cols -ne 7) { $problems += "$($r.rule): $($r.cols) columns, want 7" }
    if ($r.decision -notin 'error', 'baseline', 'off') { $problems += "$($r.rule): decision '$($r.decision)' is not error, baseline or off" }
    if (-not $r.reason) { $problems += "$($r.rule): no reason" }
}
foreach ($d in $rows | Group-Object rule | Where-Object Count -gt 1) { $problems += "$($d.Name): listed $($d.Count) times" }
$off = @($rows | Where-Object decision -eq 'off' | ForEach-Object rule | Sort-Object)
$text = Get-Content -Raw -LiteralPath $cfg
$m = [regex]::Match($text, '(?s)# BEGIN analyzer-rules-off\r?\n\[\*\.cs\]\r?\n(.*?)# END analyzer-rules-off')
if (-not $m.Success) { $problems += '.editorconfig has no analyzer-rules-off block' }
else {
    $inCfg = @([regex]::Matches($m.Groups[1].Value, 'dotnet_diagnostic\.(\w+)\.severity = none') | ForEach-Object { $_.Groups[1].Value } | Sort-Object)
    foreach ($x in $off | Where-Object { $_ -notin $inCfg }) { $problems += "$x is off in the list but not set to none in .editorconfig" }
    foreach ($x in $inCfg | Where-Object { $_ -notin $off }) { $problems += "$x is set to none in .editorconfig but the list does not say off" }
}
if ($Check) {
    if ($problems) { $problems; Write-Host "ANALYZER RULES: $($problems.Count) difference(s)" -ForegroundColor Red; exit 1 }
    Write-Host "analyzer rules hold: $($rows.Count) rules, $($off.Count) off in .editorconfig"; exit 0
}
if ($problems | Where-Object { $_ -notmatch 'editorconfig' }) { $problems; throw 'the list itself is wrong' }
$block = "# BEGIN analyzer-rules-off`n[*.cs]`n" + (($off | ForEach-Object { "dotnet_diagnostic.$_.severity = none" }) -join "`n") + "`n# END analyzer-rules-off"
$new = [regex]::Replace($text, '(?s)# BEGIN analyzer-rules-off.*?# END analyzer-rules-off', $block.Replace('$', '$$'))
Set-Content -LiteralPath $cfg -Value $new -NoNewline
Write-Host "wrote $($off.Count) rules to $cfg"
