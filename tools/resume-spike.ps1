# Resume spike (RES-0001): does a Claude Code session carry on when its conversation is copied under another
# folder's key? Makes a short Haiku session in folder A (it reads a secret word from a file, runs a command with a
# long output so Claude keeps a tool-results side folder, and writes a note), copies the conversation into the key
# folder for folder B, resumes it from B and asks for the word and the folder it is in. Then the edge checks: the id
# resumed from a folder with no copy, and resumed from A while B has a copy too.
#   pwsh -NoProfile -File tools/resume-spike.ps1 [-A dir] [-B dir] [-SideFolder] [-Edges] [-Session id]
# -SideFolder copies the session's sibling folder (tool-results, subagents) as well as the .jsonl.
# -Session reuses a session made by an earlier run in A instead of making a new one.
# Everything goes to .shots/resume-spike/<time>.log: each command, Claude's whole output, the key folders.
# It writes into the real ~/.claude/projects (or $env:CLAUDE_CONFIG_DIR/projects): only under A's, B's and C's keys.
param(
    [string]$A,
    [string]$B,
    [switch]$SideFolder,
    [switch]$Edges,
    [string]$Session,
    [string]$Model = 'haiku'
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot/..").Path
$out = Join-Path $repo '.shots/resume-spike'
if (-not $A) { $A = Join-Path $out 'a' }
if (-not $B) { $B = Join-Path $out 'b-other path' }
$C = Join-Path $out 'c-no-copy'
New-Item -ItemType Directory -Force $out, $A, $B, $C | Out-Null
$A = (Resolve-Path -LiteralPath $A).Path; $B = (Resolve-Path -LiteralPath $B).Path; $C = (Resolve-Path -LiteralPath $C).Path
$log = Join-Path $out ((Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
function Write-SpikeLog([string]$text) { $text | Tee-Object -FilePath $log -Append | Out-Host }

$config = if ($env:CLAUDE_CONFIG_DIR) { $env:CLAUDE_CONFIG_DIR } else { Join-Path $HOME '.claude' }
$projects = Join-Path $config 'projects'
# The key Claude Code files a folder's sessions under: every character that isn't a letter or digit becomes '-'.
function Get-Key([string]$folder) { [regex]::Replace($folder, '[^A-Za-z0-9]', '-') }
function Get-KeyFolder([string]$folder) { Join-Path $projects (Get-Key $folder) }

$secret = 'ultramarine-' + (Get-Random -Maximum 9999)
$word = 'The secret word is ' + $secret + '.'

function Invoke-Spike([string]$cwd, [string[]]$claudeArgs) {
    Write-SpikeLog "`n> cd `"$cwd`"; claude $($claudeArgs -join ' ')"
    Push-Location -LiteralPath $cwd
    try {
        $text = & claude @claudeArgs 2>&1 | Out-String
        $code = $LASTEXITCODE
    } finally { Pop-Location }
    Write-SpikeLog "exit $code"
    Write-SpikeLog $text.TrimEnd()
    $json = $null
    try { $json = ($text.Trim() -split "`n" | Where-Object { $_.TrimStart().StartsWith('{') } | Select-Object -Last 1) | ConvertFrom-Json } catch { }
    [pscustomobject]@{ Exit = $code; Text = $text; Json = $json }
}

Write-SpikeLog "Resume spike, $(Get-Date -Format 'yyyy-MM-dd HH:mm')"
Write-SpikeLog "claude: $((& claude --version) -join ' ')"
Write-SpikeLog "OS: $([System.Runtime.InteropServices.RuntimeInformation]::OSDescription)"
Write-SpikeLog "Claude projects folder: $projects"
Write-SpikeLog "A: $A`n   key $(Get-Key $A)"
Write-SpikeLog "B: $B`n   key $(Get-Key $B)"
Write-SpikeLog "C: $C`n   key $(Get-Key $C)"

foreach ($f in $A, $B) {
    Set-Content -LiteralPath (Join-Path $f 'big.txt') -Value ((1..4000 | ForEach-Object { "line $_ of a long file the spike prints so its output is kept in a side folder" }) -join "`n")
}

if (-not $Session) {
    Set-Content -LiteralPath (Join-Path $A 'secret.txt') -Value $word
    $make = Invoke-Spike $A @('-p', '--model', $Model, '--output-format', 'json', '--allowedTools', 'Read,Write,Bash', '--',
        'Read secret.txt and remember the word in it. Then run the shell command: cat big.txt (and say how many lines it printed). Then write a file note.txt saying you were here. Reply with one short line; do not repeat the secret word.')
    $Session = $make.Json.session_id
    if (-not $Session) { Write-SpikeLog 'No session id came back; stopping.'; exit 1 }
}
$secret = ((Get-Content -LiteralPath (Join-Path $A 'secret.txt') -Raw) -replace '.*The secret word is ([^.\s]+).*', '$1').Trim()
Write-SpikeLog "`nsession $Session, secret word $secret"

$fromFile = Join-Path (Get-KeyFolder $A) "$Session.jsonl"
$fromSide = Join-Path (Get-KeyFolder $A) $Session
Write-SpikeLog "A's conversation: $fromFile ($(if (Test-Path -LiteralPath $fromFile) { (Get-Item -LiteralPath $fromFile).Length } else { 'missing' }) bytes)"
if (Test-Path -LiteralPath $fromSide) {
    Write-SpikeLog "A's side folder: $fromSide"
    Get-ChildItem -LiteralPath $fromSide -Recurse -File | ForEach-Object { Write-SpikeLog "   $($_.FullName.Substring($fromSide.Length + 1)) $($_.Length) bytes" }
} else { Write-SpikeLog "A's side folder: none" }

function Invoke-Ask([string]$cwd, [string]$label) {
    $r = Invoke-Spike $cwd @('-p', '--model', $Model, '--output-format', 'json', '--resume', $Session,
        'What was the secret word you read earlier? And what is your current working directory? Answer in two short lines.')
    $answer = if ($r.Json) { "$($r.Json.result)" } else { $r.Text }
    $knew = $answer -match [regex]::Escape($secret)
    $sid = if ($r.Json) { $r.Json.session_id } else { '' }
    Write-SpikeLog "RESULT $label`: exit $($r.Exit), knew the word: $knew, session $sid$(if ($sid -and $sid -ne $Session) { ' (a new one)' })"
    [pscustomobject]@{ Label = $label; Exit = $r.Exit; Knew = $knew; Answer = $answer.Trim(); SessionId = $sid }
}

# Copy into B's key, fresh each run.
$toFolder = Get-KeyFolder $B
if (Test-Path -LiteralPath $toFolder) { Remove-Item -LiteralPath $toFolder -Recurse -Force }
New-Item -ItemType Directory -Force $toFolder | Out-Null
Copy-Item -LiteralPath $fromFile -Destination $toFolder
if ($SideFolder -and (Test-Path -LiteralPath $fromSide)) { Copy-Item -LiteralPath $fromSide -Destination $toFolder -Recurse }
Write-SpikeLog "`nCopied into $toFolder$(if ($SideFolder) { ' (with the side folder)' } else { ' (the .jsonl only)' })"
$before = (Get-Item -LiteralPath (Join-Path $toFolder "$Session.jsonl")).Length
$results = @(Invoke-Ask $B ("B, " + $(if ($SideFolder) { 'file + side folder' } else { 'file only' })))
$after = (Get-Item -LiteralPath (Join-Path $toFolder "$Session.jsonl")).Length
$aAfter = (Get-Item -LiteralPath $fromFile).Length
Write-SpikeLog "B's copy grew from $before to $after bytes; A's file is $aAfter bytes"
Get-ChildItem -LiteralPath $toFolder | ForEach-Object { Write-SpikeLog "   in B's key folder: $($_.Name)" }

if ($Edges) {
    $cFolder = Get-KeyFolder $C
    if (Test-Path -LiteralPath $cFolder) { Remove-Item -LiteralPath $cFolder -Recurse -Force }
    $results += Invoke-Ask $C 'C, no copy'
    $results += Invoke-Ask $A 'A, while B has a copy too'
    Write-SpikeLog "A's file is now $((Get-Item -LiteralPath $fromFile).Length) bytes; B's $((Get-Item -LiteralPath (Join-Path $toFolder "$Session.jsonl")).Length)"
}

Write-SpikeLog "`nSummary (session $Session, word $secret):"
$results | ForEach-Object { Write-SpikeLog ("  {0,-32} exit {1}  knew word: {2}  answer: {3}" -f $_.Label, $_.Exit, $_.Knew, ($_.Answer -replace '\s+', ' ')) }
Write-SpikeLog "Log: $log"
