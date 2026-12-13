# Start-up of a lean agent against a default one (WOR-0471, follow-up to WOR-0467): starts real Claude Code sessions the
# way Darg starts an agent (claude -p over stream-json, --strict-mcp-config, the PowerShell tool) and times, from the
# process start, the `system init` line and the first reply to "Reply with only the word ok.".
#   default: the project's ticked MCP servers (-McpConfig) and the person's hooks.
#   lean:    what a profile with `MCP: none` and `Hooks: off` passes: --strict-mcp-config with nothing named, and
#            --settings {"disableAllHooks": true} (ModelProfiles.NoHooksArgs).
# Runs alternate default, lean, default, lean… so machine load lands on both. Prints a table and a median line.
#   pwsh -File tools/perf/lean-vs-default.ps1 -Cwd D:/GitHub/ThePhilipWilson/Darg -McpConfig mcp.json -Runs 5
param(
    [string]$Cwd = (Get-Location).Path,
    [Parameter(Mandatory)][string]$McpConfig,
    [int]$Runs = 5,
    [string]$Model = 'haiku',
    [int]$TimeoutSeconds = 90
)
$ErrorActionPreference = 'Stop'
$noHooks = Join-Path ([IO.Path]::GetTempPath()) 'darg-lean-nohooks.json'
Set-Content -LiteralPath $noHooks -Value '{"disableAllHooks": true}' -NoNewline

function Invoke-Variant([string]$Name) {
    $args = @('-p', '--input-format', 'stream-json', '--output-format', 'stream-json', '--verbose',
        '--include-partial-messages', '--permission-prompt-tool', 'stdio', '--model', $Model,
        '--no-session-persistence', '--strict-mcp-config', '--disallowedTools', 'Bash')
    if ($Name -eq 'default') { $args += @('--mcp-config', $McpConfig) } else { $args += @('--settings', $noHooks) }
    $psi = [Diagnostics.ProcessStartInfo]::new((Get-Command claude).Source)
    foreach ($a in $args) { $psi.ArgumentList.Add($a) }
    $psi.WorkingDirectory = $Cwd
    $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
    $psi.Environment['CLAUDE_CODE_USE_POWERSHELL_TOOL'] = '1'
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($psi)
    $null = $p.StandardError.ReadToEndAsync()
    $msg = @{ type = 'user'; message = @{ role = 'user'; content = 'Reply with only the word ok.' } } | ConvertTo-Json -Compress -Depth 5
    $p.StandardInput.WriteLine($msg); $p.StandardInput.Flush()
    $init = $null; $reply = $null; $mcp = ''
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        $t = $p.StandardOutput.ReadLineAsync()
        if (-not $t.Wait([TimeSpan]::FromSeconds($TimeoutSeconds - $sw.Elapsed.TotalSeconds))) { break }
        $line = $t.Result; if ($null -eq $line) { break }
        $j = try { $line | ConvertFrom-Json } catch { continue }
        if ($j.type -eq 'system' -and $j.subtype -eq 'init' -and $null -eq $init) {
            $init = $sw.Elapsed.TotalSeconds
            $mcp = (@($j.mcp_servers) | ForEach-Object { "$($_.name):$($_.status)" }) -join ','
        }
        if ($j.type -eq 'assistant' -and $null -eq $reply) { $reply = $sw.Elapsed.TotalSeconds }
        if ($j.type -eq 'result') { break }
    }
    try { taskkill /PID $p.Id /T /F *> $null } catch { }
    [pscustomobject]@{ Variant = $Name; Init = $init; FirstReply = $reply; Mcp = $mcp }
}

$rows = for ($i = 1; $i -le $Runs; $i++) { foreach ($v in 'default', 'lean') { $r = Invoke-Variant $v; $r | Add-Member Run $i -PassThru } }
$rows | ForEach-Object { '{0} {1,-8} init {2,5:N2} s  first reply {3,5:N2} s  mcp [{4}]' -f $_.Run, $_.Variant, $_.Init, $_.FirstReply, $_.Mcp }
function Median($xs) { $s = @($xs | Where-Object { $null -ne $_ } | Sort-Object); if ($s.Count) { $s[[int][math]::Floor(($s.Count - 1) / 2)] + 0 } }
foreach ($v in 'default', 'lean') {
    $g = $rows | Where-Object Variant -eq $v
    'median {0,-8} init {1:N2} s  first reply {2:N2} s  (n={3})' -f $v, (Median $g.Init), (Median $g.FirstReply), $g.Count
}
