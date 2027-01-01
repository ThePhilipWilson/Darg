# WOR-0609: one trial run of a headless agent on an already-done card, with or without the LSP tool.
# pwsh -NoProfile -File tools/perf/lsp-trial.ps1 -Card A -Mode lsp|nolsp -Rep 1
# Makes a throwaway worktree of the card's parent commit under .claude/worktrees/trial-*, runs claude headless the
# way Darg does (stream-json out, --strict-mcp-config, Bash off, PowerShell on), samples csharp-ls memory, writes
# a summary line to .shots/wor0609/results.jsonl. Needs csharp-ls on PATH for lsp mode.
param(
    [Parameter(Mandatory)][ValidateSet('A', 'B', 'C')][string]$Card,
    [Parameter(Mandatory)][ValidateSet('lsp', 'hint', 'force', 'off')][string]$Mode,
    [int]$Rep = 1,
    [string]$Model = 'sonnet')
$ErrorActionPreference = 'Stop'
$repo = (git rev-parse --show-toplevel).Trim()
$main = (Split-Path (git rev-parse --git-common-dir) -Parent)
$cards = @{
    A = @{ Base = 'cdfa441'; Done = 'b2cb804'; Task = 'Worktrees made under .claude/worktrees need a root .editorconfig so an older base does not read the main checkout''s analyzer errors. Make CardTravel create .claude/worktrees/.editorconfig (a comment line and `root = true`) in the repo when it brings a card branch in, next to where it excludes .claude/worktrees from git, through the IFileStore it is already given and never overwriting a file that is there. Make the CardBranch prompt tell an agent to make the same file before it adds a worktree. Pin it in CardTravelTests where the worktree is made.' }
    B = @{ Base = 'd35fb65'; Done = '76112db'; Task = 'Two tests in tests/Darg.Core.Tests should depend on the fake clock rather than the real one. (1) In ClockCoreReadsTests the StoreCache test should count how many times a record file is really read through the store probe, and prove the cache trusts a record only once the given clock says the file has settled: a clock at the file''s write time reads it twice, a clock an hour later reads it once. (2) In AgentWorktreesTests the leftover sweep test should pass the same fake clock it advanced to AgentWorktrees.Sweep, and assert the stray folder is then reported deleted and is gone.' }
    C = @{ Base = 'accc5ec'; Done = '7a9330a'; Task = 'The portrait side-scroll check in tests/Darg.Desktop.Tests/PortraitLayoutTests.cs needs a named allow-list. Add AllowedSideScrollers, an empty array of (section, content type name) pairs for horizontal scrollers allowed to hold more than their width; SideScrollers skips an allowed one and records that it was used; the section-walking test fails for an allow-list entry nothing used. Add a test that adds a 300 wide ScrollViewer holding a 2000 wide Border to the visible project panel and asserts SideScrollers names it under its section.' }
}[$Card]
$name = "trial-$Card-$Mode-$Rep"
$tree = Join-Path $main ".claude/worktrees/$name"
if (Test-Path $tree) { git -C $main worktree remove --force $tree }
git -C $main branch -D $name 2>$null | Out-Null
git -C $main worktree add $tree -b $name $cards.Base | Out-Null
$env:NUGET_PACKAGES = 'D:\nuget\packages'
$env:CLAUDE_CODE_USE_POWERSHELL_TOOL = '1'
$restore = [Diagnostics.Stopwatch]::StartNew()
dotnet restore (Join-Path $tree 'Darg.sln') -v q 2>&1 | Out-Null
$restoreSec = [math]::Round($restore.Elapsed.TotalSeconds, 1)
$dir = Join-Path $main '.shots/wor0609'
New-Item -ItemType Directory -Force $dir | Out-Null
$out = Join-Path $dir "$name.jsonl"; $err = Join-Path $dir "$name.err"
$prompt = "Work on this card in the repo at the current folder. $($cards.Task) Make the edit only: do not build, do not run tests, do not commit. $(if ($Mode -eq 'force') { 'Find every definition and every use with the LSP tool (load it first with ToolSearch select:LSP; use goToDefinition, findReferences and workspaceSymbol) rather than Grep. ' })Stop as soon as the edit is made and reply with one line saying what you changed."
$argList = @('-p', $prompt, '--output-format', 'stream-json', '--verbose', '--strict-mcp-config', '--disallowedTools', 'Bash', '--permission-mode', 'bypassPermissions', '--model', $Model)
if ($Mode -eq 'off') { $off = Join-Path $dir 'off-settings.json'; Set-Content $off '{"enabledPlugins":{"csharp-lsp@claude-plugins-official":false}}'; $argList += @('--settings', $off) }
if ($Mode -eq 'hint') { $argList += @('--append-system-prompt', 'For C# symbols (where something is defined, what uses it) prefer the LSP tool (goToDefinition, findReferences, workspaceSymbol) over Grep.') }
Get-Process csharp-ls -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 1
$sw = [Diagnostics.Stopwatch]::StartNew()
$p = Start-Process claude -ArgumentList ($argList | ForEach-Object { '"' + ($_ -replace '"', '\"') + '"' }) -WorkingDirectory $tree -RedirectStandardOutput $out -RedirectStandardError $err -PassThru -NoNewWindow
$peakWs = 0; $peakPriv = 0; $lsFirst = $null
while (-not $p.HasExited) {
    $ls = Get-Process -Name 'csharp-ls' -ErrorAction SilentlyContinue
    if ($ls) {
        if ($null -eq $lsFirst) { $lsFirst = $sw.Elapsed.TotalSeconds }
        $ws = ($ls | Measure-Object WorkingSet64 -Sum).Sum / 1MB; $pv = ($ls | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB
        if ($ws -gt $peakWs) { $peakWs = $ws }; if ($pv -gt $peakPriv) { $peakPriv = $pv }
    }
    Start-Sleep -Milliseconds 500
}
$total = [math]::Round($sw.Elapsed.TotalSeconds, 1)
$lines = Get-Content $out | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } }
$result = $lines | Where-Object type -eq 'result' | Select-Object -Last 1
$tools = @($lines | Where-Object { $_.type -eq 'assistant' } | ForEach-Object { $_.message.content } | Where-Object type -eq 'tool_use')
$lspCalls = @($tools | Where-Object name -eq 'LSP')
$ops = ($lspCalls | ForEach-Object { $_.input.operation }) -join ','
# first LSP call to its result: how long the server took to answer (start time of the server on the first call)
$firstCall = $null; $firstAnswerSec = $null
if ($lspCalls.Count -gt 0) {
    $id = $lspCalls[0].id
    $callMsg = $lines | Where-Object { $_.type -eq 'assistant' -and ($_.message.content | Where-Object { $_.type -eq 'tool_use' -and $_.id -eq $id }) } | Select-Object -First 1
    $resMsg = $lines | Where-Object { $_.type -eq 'user' -and ($_.message.content | Where-Object { $_.type -eq 'tool_result' -and $_.tool_use_id -eq $id }) } | Select-Object -First 1
    if ($callMsg.timestamp -and $resMsg.timestamp) { $firstAnswerSec = [math]::Round(([datetime]$resMsg.timestamp - [datetime]$callMsg.timestamp).TotalSeconds, 1) }
}
$u = $result.usage
$diff = (git -C $tree diff --stat | Out-String).Trim()
git -C $tree diff > (Join-Path $dir "$name.diff")
$row = [ordered]@{
    card = $Card; mode = $Mode; rep = $Rep; model = $Model; seconds = $total; restoreSeconds = $restoreSec
    input = $u.input_tokens; output = $u.output_tokens; cacheRead = $u.cache_read_input_tokens; cacheWrite = $u.cache_creation_input_tokens
    costUsd = $result.total_cost_usd; turns = $result.num_turns; toolCalls = $tools.Count; lspCalls = $lspCalls.Count; lspOps = $ops
    firstLspAnswerSeconds = $firstAnswerSec; lsPeakWorkingSetMB = [math]::Round($peakWs); lsPeakPrivateMB = [math]::Round($peakPriv)
    diffStat = ($diff -replace "`r?`n", ' | ')
}
($row | ConvertTo-Json -Compress) | Add-Content (Join-Path $dir 'results.jsonl')
$row | ConvertTo-Json




