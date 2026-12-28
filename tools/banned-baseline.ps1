# WOR-0479, WOR-0488: the counted baseline (src/.editorconfig), per file and per rule with a count that may only go down.
#   pwsh -File tools/banned-baseline.ps1            rewrite the baseline from what the compiler finds now
#   pwsh -File tools/banned-baseline.ps1 -Check     fail if any file's count for any rule differs from the baseline
# The rules are the ones banned-api.survey.globalconfig names (RS0030, the banned APIs, and the IDisposableAnalyzers rules
# kept from SEA-0001). Both build Darg.Core and Darg.Desktop in survey mode (-p:BannedApiSurvey=true: every counted rule is
# a warning and no baseline applies), so the counts are the compiler's, not a text search's. Writing the baseline refuses to
# raise a count or add a file unless -AllowGrowth is given (it never should be: fix the code, or for RS0030 move the call
# into an adapter). -Log reads a survey build's output from a file instead of building, and -Config names another baseline
# file; the tests use both. -Rule SEAM001 (any counted rule ID) checks or lowers that rule alone and leaves every other rule's
# counts as the file has them. SEAM001, a static field or property a test can swap, joined in WOR-0485 (SEAM002 has no baseline).
param([switch]$Check, [switch]$AllowGrowth, [string]$Log, [string]$Config, [string]$TestsConfig, [string]$Rule)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$cfg = if ($Config) { $Config } else { Join-Path $repo 'src/.editorconfig' }
# SEA-0005: the two test projects are counted too, in tests/.editorconfig, for the banned calls and the swappable statics only (RS0030, SEAM001).
# A run given -Config alone (the unit tests of this script) has no tests baseline unless -TestsConfig names one.
$testsCfg = if ($TestsConfig) { $TestsConfig } elseif ($Config) { $null } else { Join-Path $repo 'tests/.editorconfig' }
$testRules = @('RS0030', 'SEAM001')

# the counted rules: every dotnet_diagnostic.<ID>.severity line of the survey config
$rules = @(Get-Content (Join-Path $repo 'banned-api.survey.globalconfig') |
    ForEach-Object { if ($_ -match '^dotnet_diagnostic\.(?<r>[A-Za-z]+\d+)\.severity\s*=') { $Matches.r } })
if (-not $rules) { throw 'banned-api.survey.globalconfig names no rule' }
if ($Rule -and $rules -notcontains $Rule) { throw "$Rule is not a counted rule ($($rules -join ', '))" }

if ($Log) { $buildLog = Get-Content -LiteralPath $Log }
else {
    $buildLog = & dotnet build (Join-Path $repo 'src/Darg.Desktop') -p:BannedApiSurvey=true --no-incremental -v q -nologo -nodeReuse:false 2>&1 | Out-String -Stream
    if ($LASTEXITCODE -ne 0 -and -not ($buildLog -match 'warning (RS0030|IDISP)')) { $buildLog | Select-Object -Last 30; throw 'survey build failed' }
    # WOR-0548: the phone projects count CMT001 too. Mobile builds as it is; Android needs the android workload, so its files go through a probe
    # Roslyn's parser from the SDK (syntax only, so the missing workload doesn't matter); that count is held by this check, not by a build.
    $buildLog += & dotnet build (Join-Path $repo 'src/Darg.Mobile') -p:BannedApiSurvey=true --no-incremental -v q -nologo -nodeReuse:false 2>&1 | Out-String -Stream
    # SEA-0005: the test projects, against the survey builds of what they reference just made (no project reference is built again)
    foreach ($tp in 'tests/Darg.Core.Tests', 'tests/Darg.Desktop.Tests') {
        $buildLog += & dotnet build (Join-Path $repo $tp) -p:BannedApiSurvey=true -p:BuildProjectReferences=false --no-incremental -v q -nologo -nodeReuse:false 2>&1 | Out-String -Stream
    }
    $sdk = (& dotnet --list-sdks | Select-Object -Last 1) -replace '^\S+ \[(.+)\]$', '$1'
    $roslyn = Join-Path $sdk ((& dotnet --version) + '/Roslyn/bincore')
    Add-Type -Path (Join-Path $roslyn 'Microsoft.CodeAnalysis.dll'), (Join-Path $roslyn 'Microsoft.CodeAnalysis.CSharp.dll')
    foreach ($f in Get-ChildItem (Join-Path $repo 'src/Darg.Android') -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '[\\/](obj|bin)[\\/]' }) {
        $tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($f.FullName))
        foreach ($trivia in $tree.GetRoot().DescendantTrivia($null, $false)) {
            if (([Microsoft.CodeAnalysis.CSharp.SyntaxKind]$trivia.RawKind).ToString() -in 'SingleLineCommentTrivia', 'MultiLineCommentTrivia', 'SingleLineDocumentationCommentTrivia', 'MultiLineDocumentationCommentTrivia') {
                $pos = $tree.GetLineSpan($trivia.Span).StartLinePosition
                $buildLog += "$($f.FullName)($($pos.Line + 1),$($pos.Character + 1)): warning CMT001: comment"
            }
        }
    }
}

# one hit per rule, file, line and column (the build prints each warning once per target framework and again in its summary)
$hits = @{}
foreach ($l in $buildLog) {
    if ($l -match '^(?<f>.+?)\((?<line>\d+),(?<col>\d+)\): warning (?<r>[A-Za-z]+\d+)' -and $rules -contains $Matches.r) {
        $rel = [IO.Path]::GetRelativePath($repo, $Matches.f).Replace('\', '/')
        $hits["$($Matches.r)|$rel|$($Matches.line)|$($Matches.col)"] = "$rel|$($Matches.r)"
    }
}
# key: "<file>|<rule>"
$now = @{}
foreach ($k in $hits.Values) { $now[$k] = 1 + [int]$now[$k] }
# the phone projects take CMT001 only (comment-rule.props); the seam rules the analyzer also carries don't apply there
foreach ($k in @($now.Keys)) { if ($k -match '^src/Darg\.(Mobile|Android)/' -and $k -notmatch '\|CMT001$') { $now.Remove($k) } }
# an adapter (a file under Adapters/) is the one place the outside is touched: the banned-API rule doesn't apply there
foreach ($k in @($now.Keys)) { if ($k -match '/Adapters/.*\|(RS0030|SEAM001)$') { $now.Remove($k) } }
# SEA-0005: a test project is counted for the banned calls and swappable statics only; the disposal, comment and analyzer-pack rules are the app's
foreach ($k in @($now.Keys)) { if ($k -match '^tests/' -and $testRules -notcontains ($k -split '\|')[1]) { $now.Remove($k) } }

# what the baseline says now (the first format had one "# count: n" per file, all of them RS0030)
$was = @{}
$cur = $null
foreach ($pair in @(@($cfg, 'src/'), @($testsCfg, 'tests/'))) {
    if (-not $pair[0] -or -not (Test-Path $pair[0])) { continue }
    $cur = $null
    foreach ($l in @(Get-Content $pair[0])) {
        if ($l -match '^\[(?<f>Darg\..+)\]$') { $cur = $pair[1] + $Matches.f }
        elseif ($l -match '^# count(?: (?<r>[A-Za-z]+\d+))?: (?<n>\d+)$' -and $cur) {
            $r = if ($Matches.r) { $Matches.r } else { 'RS0030' }
            $was["$cur|$r"] = [int]$Matches.n
        }
    }
}

# -Rule: every other rule stays as the file has it, so only the named one can differ
if ($Rule) { foreach ($k in @($now.Keys)) { if (($k -split '\|')[1] -ne $Rule) { $now.Remove($k) } }; foreach ($k in $was.Keys) { if (($k -split '\|')[1] -ne $Rule) { $now[$k] = $was[$k] } } }

$problems = @()
foreach ($k in $now.Keys) {
    $f, $r = $k -split '\|'
    if (-not $was.ContainsKey($k)) { $problems += "NEW   $f has $($now[$k]) $r hit(s) and is not in the baseline" }
    elseif ($now[$k] -gt $was[$k]) { $problems += "UP    $f has $($now[$k]) $r hits, the baseline allows $($was[$k])" }
    elseif ($now[$k] -lt $was[$k]) { $problems += "DOWN  $f has $($now[$k]) $r hits, the baseline says $($was[$k]): lower it (run without -Check)" }
}
foreach ($k in $was.Keys) {
    if (-not $now.ContainsKey($k)) { $f, $r = $k -split '\|'; $problems += "GONE  $f has no $r hits left: take it out of the baseline (run without -Check)" }
}
$total = [int]($now.Values | Measure-Object -Sum).Sum
$fileCount = @($now.Keys | ForEach-Object { ($_ -split '\|')[0] } | Sort-Object -Unique).Count

if ($Check) {
    if ($problems) { $problems | Sort-Object; Write-Host "COUNTED BASELINE: $($problems.Count) difference(s)" -ForegroundColor Red; exit 1 }
    Write-Host "counted baseline holds: $total hits in $fileCount files ($($rules -join ', '))"
    exit 0
}
if (-not $AllowGrowth) {
    $grow = $problems | Where-Object { $_ -like 'NEW*' -or $_ -like 'UP*' }
    if ($grow) { $grow; throw 'the baseline may only go down: fix those, or for a banned call move the outside into an adapter (docs/csharp-standards.md)' }
}
function Write-Baseline($path, $prefix, $title) {
    $mineAll = @($now.Keys | Where-Object { $_.StartsWith($prefix) })
    $n = [int]($mineAll | ForEach-Object { $now[$_] } | Measure-Object -Sum).Sum
    $files = @($mineAll | ForEach-Object { ($_ -split '\|')[0] } | Sort-Object -Unique).Count
    $out = @($title) + @("# total: $n", "# files: $files", 'root = false')
    $byFile = $mineAll | Group-Object { ($_ -split '\|')[0] } | Sort-Object Name
    foreach ($g in $byFile) {
        $out += ''
        $out += "[$($g.Name.Substring($prefix.Length))]"
        $mine = @($g.Group | Sort-Object { ($_ -split '\|')[1] })
        foreach ($k in $mine) { $out += "# count $(($k -split '\|')[1]): $($now[$k])" }
        foreach ($k in $mine) { $out += "dotnet_diagnostic.$(($k -split '\|')[1]).severity = none" }
    }
    Set-Content -LiteralPath $path -Value $out -Encoding utf8
    Write-Host "wrote $path : $n hits in $files files"
}
Write-Baseline $cfg 'src/' @(
    '# The counted baseline (WOR-0479, WOR-0488; docs/csharp-standards.md). Generated by tools/banned-baseline.ps1: do not edit by hand.',
    '# Each section is a file that still has hits the build would refuse (banned outside calls, RS0030; undisposed disposables,',
    '# IDISP001, IDISP003, IDISP004, IDISP006, IDISP007, IDISP008, IDISP009, CA1001, CA2000, CA2213, S2953, S2930; static hooks a test swaps, SEAM001; comments, CMT001, WOR-0548, in Core, Desktop, Mobile and Android), with how many of each. A count may only go down: tools/banned-baseline.ps1 -Check',
    '# (run by tools/test.ps1) fails when one changes, up or down, or when a rule gains a hit in a file not listed.'
)
if ($testsCfg) {
    Write-Baseline $testsCfg 'tests/' @(
        '# The test projects'' counted baseline (SEA-0005; docs/csharp-standards.md, Tests). Generated by tools/banned-baseline.ps1: do not edit by hand.',
        '# Each section is a test file that still calls the outside directly (a banned call, RS0030, or a static a test swaps, SEAM001), with how many of each.',
        '# A count may only go down: tools/banned-baseline.ps1 -Check (run by tools/test.ps1) fails when one changes, up or down, or when a file not listed gains a hit.'
    )
}
