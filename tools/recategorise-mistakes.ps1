<#
One-off (RIG-0009): put Darg's own mistake log on the fixed category list and give every entry a Class line.
Past entries change only in their Category line and the Class line added under it; the schema and Categories
sections at the top are brought up to MistakeLog.Header. Run once: pwsh -File tools/recategorise-mistakes.ps1 -Path <mistake_log.md>
Entries are keyed by their position among the log's level-3 headings (the schema example counts as 1), which
is stable because the log is append-only. -Check reads and validates but writes nothing.
#>
param([Parameter(Mandatory)][string]$Path, [switch]$Check)
$ErrorActionPreference = 'Stop'

# category -> "entry-number class" rows
$rows = [ordered]@{
    'workflow-skip'          = '2 work-without-card; 10 handoff-with-unrun-checks; 13 handoff-with-unrun-checks; 15 push-before-suite; 46 duplicate-work; 49 committed-conflict-markers; 51 push-before-divergence-check; 53 push-before-divergence-check; 54 push-before-divergence-check; 55 push-before-divergence-check; 71 push-before-scan-result; 83 push-before-scan-result; 95 push-before-scan-result; 131 test-in-main-checkout; 138 loop-before-first-run; 155 fan-out-before-smoke; 156 duplicate-work; 157 test-in-main-checkout'
    'default-trust'          = '3 guess-before-reading-source; 25 test-isolation-env-var; 33 invented-card-field; 52 restore-without-twin-check; 66 unread-api; 80 overwrote-evidence; 81 unchecked-bulk-input; 82 unread-api; 109 unverified-test-premise; 111 unverified-ui-premise'
    'premature-claim'        = '18 sync-only-check; 20 unchecked-fix-sent-to-qa; 93 unverified-plan-step; 141 unverified-cause; 152 qa-passed-unrun-suite'
    'plan-drift'             = '29 framed-as-board-machinery'
    'convention-miss'        = '8 attribution-footer; 12 choice-in-prose; 19 board-json-line-endings; 35 board-json-line-endings; 37 attribution-footer; 56 attribution-footer; 58 attribution-footer; 59 attribution-footer; 63 choice-in-prose; 69 live-env-vars-in-qa-copy; 70 attribution-footer; 73 attribution-footer; 74 attribution-footer; 86 attribution-footer; 88 private-name-in-public-file; 91 attribution-footer; 92 attribution-footer; 96 unchecked-docs-test; 99 attribution-footer; 101 attribution-footer; 103 file-in-wrong-folder; 106 attribution-footer; 108 attribution-footer; 121 test-slots-raised; 122 test-slots-raised; 134 doc-not-indexed; 147 test-memory-gate-raised; 154 gates-not-causes'
    'scope-creep'            = '27 built-before-asking; 158 counted-other-projects-agents'
    'measurement-gap'        = '26 restore-corrupted-file; 41 qa-without-real-ui; 47 break-check-broke-nothing; 60 test-without-wiring; 72 stale-build-after-restore; 76 test-rerun-never-ran; 77 overwrote-failure-output; 84 qa-script-wrong-expectation; 85 stale-build-after-restore; 87 negative-check-wrong-reason; 102 test-without-trigger; 125 evidence-out-of-order; 127 masked-exit-code; 136 stale-build-after-restore; 137 stale-build-no-build; 139 stale-build-after-restore; 143 stale-build-after-restore; 149 stale-build-no-build; 150 evidence-removed-before-read; 153 file-where-darg-never-looks'
    'instruction-mishandled' = '4 literal-reading-not-offered; 16 taste-call-left-to-user; 22 rework-half-done; 50 report-only-in-chat'
    'unauthorised-action'    = '21 stray-api-call; 34 real-input-to-foreign-window; 48 real-input-to-foreign-window; 128 bypass-permissions-probe; 145 broad-process-kill'
    'shell-escaping'         = '5 backslash-heredoc; 7 unquoted-path; 11 backslash-heredoc; 17 backslash-heredoc; 23 backslash-heredoc; 24 backslash-heredoc; 30 backslash-heredoc; 32 backslash-heredoc; 38 backslash-heredoc; 39 backslash-heredoc; 40 backslash-heredoc; 45 sed-escaped-newline; 68 backslash-heredoc; 89 backslash-heredoc; 100 backslash-heredoc; 124 backslash-heredoc; 126 backslash-heredoc; 151 nested-shell-quoting'
    'destructive-git'        = '28 force-remove-worktree; 31 soft-reset-moved-branch; 36 force-remove-worktree; 42 soft-reset-moved-branch; 44 checkout-over-uncommitted; 57 checkout-over-uncommitted; 61 checkout-over-uncommitted; 62 checkout-over-uncommitted; 75 checkout-over-uncommitted; 79 soft-reset-moved-branch; 94 checkout-over-uncommitted; 98 checkout-over-uncommitted; 105 checkout-over-uncommitted; 107 command-in-wrong-checkout; 110 checkout-over-uncommitted; 114 worktree-prune; 115 command-in-wrong-checkout; 118 worktree-prune; 129 failed-revert-left-mutation; 133 checkout-over-uncommitted; 140 checkout-over-uncommitted; 148 bare-stash-in-worktree'
    'job-handling'           = '67 timeout-behind-slot-queue; 90 masked-exit-code; 97 timeout-behind-slot-queue; 104 chained-on-failed-rebase; 112 filtered-only-output; 113 background-job-killed; 120 chained-on-failed-rebase; 132 timeout-behind-slot-queue; 135 waited-on-dead-job'
    'tool-misuse'            = '6 bulk-sed-edit; 9 nuget-config-overwrite; 14 restart-pressed-in-test-app; 43 pm-clear-on-debug-build; 130 half-made-test-clone; 144 nuget-config-overwrite; 146 relative-path-wrong-target; 159 edit-swallowed-line'
    'concurrent-work'        = '64 branch-picked-up-by-other-agent; 65 committed-others-staged-file; 78 cleanup-killed-others-processes; 116 test-slot-held; 117 moved-worktree-in-use; 119 test-run-beside-queued-suite; 123 test-in-worktree-being-edited; 142 test-class-beside-full-suite'
}
$cats = @($rows.Keys)
$map = @{}
foreach ($cat in $cats) {
    foreach ($r in $rows[$cat] -split ';') {
        $n, $cls = $r.Trim() -split '\s+', 2
        if ($map.ContainsKey([int]$n)) { throw "entry $n is mapped twice" }
        $map[[int]$n] = @($cat, $cls)
    }
}

$raw = [IO.File]::ReadAllText($Path)
$eol = if ($raw.Contains("`r`n")) { "`r`n" } else { "`n" }
$lines = $raw.Replace("`r`n", "`n") -split "`n"
$out = New-Object System.Collections.Generic.List[string]
$n = 0; $fence = $false; $seen = @{}
foreach ($l in $lines) {
    if ($l.TrimStart().StartsWith('```')) { $fence = -not $fence }
    if ($l -match '^### ') { $n++ }
    if (-not $fence -and $n -ge 2 -and $l -match '^- \*\*Category:\*\*') {
        if ($n -gt 159) { $out.Add($l); continue }   # written after this script was made: new entries go by the new schema
        if (-not $map.ContainsKey($n)) { throw "entry $n has no mapping" }
        $cat, $cls = $map[$n]
        $seen[$n] = 1
        $out.Add("- **Category:** ``$cat``"); $out.Add("- **Class:** ``$cls``")
        continue
    }
    $out.Add($l)
}
$missing = @($map.Keys | Where-Object { -not $seen.ContainsKey($_) })
if ($missing.Count) { throw "mapped entries never matched a Category line: $($missing -join ',')" }
"$($seen.Count) entries re-categorised; $n headings (the schema example is heading 1)"

$text = $out -join "`n"
$text = $text.Replace('- **Category:** `one-of-the-categories`', '- **Category:** `one-of-the-categories-below`' + "`n" + '- **Class:** `a-specific-nameable-mistake`')
$catList = ($cats | ForEach-Object { "- ``$_``" }) -join "`n"
$fixed = "Use exactly one of these. The list is fixed: Darg shows any other word as unknown and does not count it as a category. If none fits, use the closest and say why in Notes."
$class = "The Class line names the specific mistake in a lowercase-hyphenated slug (``attribution-footer``, ``backslash-heredoc``, ``checkout-over-uncommitted``), reusing an earlier entry's slug when it is the same mistake. The category says what kind of failure it was; the class says which one, and Darg counts by both."
$top = "## Categories`n`n$catList`n`n$fixed`n`n## Class`n`n$class`n`n## Entries"
$text = [regex]::Replace($text, '(?s)## Categories\n.*?\n## Entries', { param($m) $top })
$text = $text.Replace('counts each category; 3 of one', 'counts each category and class; 3 of one')
if ($Check) { 'check only, nothing written'; return }
[IO.File]::WriteAllText($Path, $text.Replace("`n", $eol))
'written'
