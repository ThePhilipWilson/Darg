# WOR-0505: which tests a change needs. Reads tools/test-areas.json (docs/test-areas.md explains it).
#   pwsh -File tools/test-select.ps1                      what the branch's changes need, against main
#   pwsh -File tools/test-select.ps1 -Base origin/main    against another base
#   pwsh -File tools/test-select.ps1 -Files a.cs,b.cs     for named files (repo-relative) instead of git's
#   pwsh -File tools/test-select.ps1 -Area sync,boards    the filter for named areas
#   pwsh -File tools/test-select.ps1 -List                the areas, and each one's test classes
#   pwsh -File tools/test-select.ps1 -Audit               test classes in no area (they run only in the full suite)
# tools/test.ps1 -Area / -Changed call it. It writes the decision as text and, when dot-sourced or called with `&`,
# returns an object: Mode (Full, Areas, None), Areas, Filter (a dotnet test --filter expression), Reasons.
# The safe default is the full suite: a changed source file in no area, a project or props file, a shared test helper or
# the test tooling itself selects Full, and says which file did.
param([string]$Base = 'main', [string[]]$Files, [string[]]$Area, [switch]$List, [switch]$Audit, [switch]$Quiet)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$cfg = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'test-areas.json') -Raw | ConvertFrom-Json
$areas = [ordered]@{}
foreach ($p in $cfg.areas.PSObject.Properties) { $areas[$p.Name] = @($p.Value) }

function Test-Prefix([string]$name, [string]$prefix) {
    if ($prefix.EndsWith('$')) { return $name -eq $prefix.TrimEnd('$') }
    $name.StartsWith($prefix, [StringComparison]::Ordinal)
}
function Get-AreasOf([string]$name) { @($areas.Keys | Where-Object { $a = $_; @($areas[$a] | Where-Object { Test-Prefix $name $_ }).Count }) }
function Get-Filter([string[]]$names) {
    $tokens = foreach ($n in $names) { foreach ($p in $areas[$n]) { if ($p.EndsWith('$')) { "FullyQualifiedName~.$($p.TrimEnd('$'))." } else { "FullyQualifiedName~.$p" } } }
    ($tokens | Select-Object -Unique) -join '|'
}
function Get-TestClasses {
    foreach ($proj in 'Darg.Core.Tests', 'Darg.Desktop.Tests') {
        foreach ($f in Get-ChildItem -LiteralPath (Join-Path $repo "tests/$proj") -Filter *.cs -File) {
            [pscustomobject]@{ Project = $proj; Name = $f.BaseName }
        }
    }
}

if ($List) {
    $classes = @(Get-TestClasses)
    foreach ($a in $areas.Keys) {
        $in = @($classes | Where-Object { (Get-AreasOf $_.Name) -contains $a })
        "{0,-9} {1} test files: {2}" -f $a, $in.Count, (($in | ForEach-Object { $_.Name } | Select-Object -Unique) -join ' ')
    }
    return
}
if ($Audit) {
    $helpers = $cfg.everythingPatterns
    $none = @(Get-TestClasses | Where-Object { -not (Get-AreasOf $_.Name) } | Where-Object { $f = "tests/$($_.Project)/$($_.Name).cs"; -not @($helpers | Where-Object { $f -match $_ }).Count })
    "$($none.Count) test files in no area (full suite only):"
    $none | ForEach-Object { "  $($_.Project)/$($_.Name)" }
    return
}

$reasons = [System.Collections.Generic.List[string]]::new()
$picked = [System.Collections.Generic.List[string]]::new()
$extra = [System.Collections.Generic.List[string]]::new()   # changed test classes outside every area: run by their own name
$full = $false

if ($Area) {
    foreach ($a in ($Area | ForEach-Object { $_ -split ',' } | Where-Object { $_ })) {
        if (-not $areas.Contains($a)) { throw "No area '$a'. Areas: $($areas.Keys -join ', ')." }
        $picked.Add($a)
    }
} else {
    if (-not $Files) {
        Push-Location $repo
        try {
            $mb = (& git merge-base HEAD $Base 2>$null)
            if ($LASTEXITCODE -ne 0 -or -not $mb) { $mb = 'HEAD' }
            $Files = @(& git diff --name-only $mb) + @(& git ls-files --others --exclude-standard) | Where-Object { $_ } | Select-Object -Unique
        } finally { Pop-Location }
    }
    foreach ($raw in $Files) {
        $f = $raw -replace '\\', '/'
        if (@($cfg.ignorePatterns | Where-Object { $f -match $_ }).Count) { continue }
        if ($cfg.everything -contains $f -or @($cfg.everythingPatterns | Where-Object { $f -match $_ }).Count) { $full = $true; $reasons.Add("$f is shared (every test uses it)"); continue }
        if ($f -notmatch '\.(cs|axaml|xaml|py|ps1|json|txt)$' -and $f -notmatch '^(src|tests|tools)/') { continue }   # not code: README, images
        $name = [IO.Path]::GetFileNameWithoutExtension($f)
        if ($name -match '\.axaml$') { $name = [IO.Path]::GetFileNameWithoutExtension($name) }
        $hit = @(Get-AreasOf $name)
        if ($f -match '^src/' -and $cfg.sharedSource -contains $name) { $full = $true; $reasons.Add("$f is shared code (many areas use it)"); continue }
        if ($f -match '^tests/') {
            if ($hit) { $hit | ForEach-Object { if (-not $picked.Contains($_)) { $picked.Add($_) } } }
            elseif ($name -match 'Tests$') { $extra.Add($name); $reasons.Add("$f is in no area: that class alone") }
            else { $full = $true; $reasons.Add("$f is test code in no area") }
            continue
        }
        if ($f -notmatch '^src/') { $full = $true; $reasons.Add("$f is tooling the tests depend on"); continue }
        if ($hit) { $hit | ForEach-Object { if (-not $picked.Contains($_)) { $picked.Add($_) } } }
        else { $full = $true; $reasons.Add("$f is in no area (shared code)") }
    }
}

$mode = if ($full) { 'Full' } elseif ($picked.Count -or $extra.Count) { 'Areas' } else { 'None' }
$filter = $null
if ($mode -eq 'Areas') {
    $parts = @()
    if ($picked.Count) { $parts += Get-Filter $picked }
    foreach ($e in $extra) { $parts += "FullyQualifiedName~.$e." }
    $filter = $parts -join '|'
}
$result = [pscustomobject]@{ Mode = $mode; Areas = @($picked); Filter = $filter; Reasons = @($reasons) }
if (-not $Quiet) {
    switch ($mode) {
        'Full'  { Write-Host "Full suite: $($reasons -join '; ')" -ForegroundColor Yellow }
        'Areas' { Write-Host "Areas: $((@($picked) + @($extra)) -join ', ')`n--filter `"$filter`"" -ForegroundColor Cyan }
        'None'  { Write-Host 'No change that needs a test (docs, cards, notes only).' -ForegroundColor Green }
    }
}
$result
