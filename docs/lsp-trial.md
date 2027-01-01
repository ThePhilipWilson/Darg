# C# language server for agents: trial (WOR-0609, run on 2027-01-01)

Question: does a working C# language server save agents tokens on real Darg work, and what does it cost?

## Does the LSP tool work in a headless Darg agent?

Yes, with plain `csharp-ls` and no proxy. Claude Code 2.1.326, `claude -p --output-format stream-json --verbose --strict-mcp-config --disallowedTools Bash` in a worktree of `Darg.sln`: the `LSP` tool is offered (as a deferred tool, loaded with `ToolSearch select:LSP`) and answered `workspaceSymbol` and `findReferences` across Core and the test projects. No hang. CSharpLspAdapter and the Roslyn proxy were not needed.

What it took:

- `dotnet tool install --global csharp-ls` fails on this machine: the latest two versions (0.30.0, 0.29.0) have no `DotnetToolSettings.xml` for the installed SDKs ("Settings file 'DotnetToolSettings.xml' was not found in the package"). **0.28.0 installs and works** (`--version 0.28.0`). It is installed now.
- The plugin (`csharp-lsp@claude-plugins-official`) only names the server `csharp-ls` on PATH; with it enabled and the server installed, every session gets the tool.

## What it does when offered

Three already-done cards, each run from the card's parent commit on a throwaway worktree, Sonnet, told the card's wanted text, "edit only, no build, no tests". Two reps each per mode. Modes:

- `off`: plugin disabled for the run (`--settings` file).
- `lsp`: plugin on, tool offered, prompt unchanged (what every agent would get).
- `hint`: as lsp plus a system-prompt line preferring LSP for C# symbol lookups.
- `force`: as lsp plus the task told to load the tool and use it instead of Grep.

Cards: A = WOR-0594 (CardTravel and CardBranch, 3 files), B = WOR-0571 (two clock tests in Core.Tests), C = WOR-0598 (a test allow-list in PortraitLayoutTests).

| card | mode | LSP calls (2 runs) | output tokens | input tokens (read + write) | cache write | seconds | csharp-ls peak working set / private (MB) |
|---|---|---|---|---|---|---|---|
| A | off | 0 | 2380 | 526k | 92k | 30 | none |
| A | lsp | 0 | 2552 | 629k | 7k* | 32 | 298 / 179 |
| A | hint | 0 | 2421 | 524k | 100k | 29 | 348 / 210 |
| A | force | 7 | 3592 | 997k | 103k | 82 | 570 / 389 |
| B | off | 0 | 3324 | 688k | 94k | 39 | none |
| B | lsp | 0 | 2762 | 628k | 50k* | 36 | 354 / 213 |
| B | hint | 0 | 3560 | 801k | 95k | 38 | 222 / 132 |
| B | force | 9 | 3840 | 838k | 94k | 61 | 620 / 406 |
| C | off | 0 | 2738 | 421k | 94k | 26 | none |
| C | lsp | 0 | 2996 | 420k | 52k* | 31 | 296 / 189 |
| C | hint | 0 | 2905 | 421k | 94k | 31 | 295 / 190 |
| C | force | 4 | 2806 | 525k | 95k | 59 | 584 / 410 |

(Means of 2 runs; memory is the larger of the two. Input is cache read + cache write + uncached, summed over the turns. *Cache write is low where a run started within the prompt cache's life of an identical-prompt run just before it, so compare the input column, not cache write or cost.)

Per-run data: `tools/perf/lsp-trial.ps1` writes `.shots/wor0609/results.jsonl` (not committed); the runs' diffs are beside it.

Findings:

1. **Left to themselves, agents never use it.** 0 LSP calls in 12 runs without a nudge (and 0 in the 6 with a system-prompt hint). The tool is deferred, so an agent has to think to search for it with ToolSearch; none did. That matches the card's 0 calls in 6 days.
2. **It costs memory even unused.** csharp-ls started with every session where the plugin was on, with 0 calls: 130 to 210 MB private, 220 to 350 MB working set. Darg runs up to 15 agents at once, and a session's own claude is ~500 MB; this is another 30 to 40% on top, per agent, for nothing (WOR-0170's bluescreen was commit exhaustion).
3. **Forced, it was slower and used more tokens, not fewer.** 4 to 9 LSP calls per pair of runs; 1.6 to 2.7 times the wall time (59 to 82 s against 26 to 39 s), +25 to 90% input tokens on A and C (B: +22%), output +2 to 51%, server 390 to 410 MB private. The server's first answer took 12 to 45 s (start plus loading the solution). The calls were nearly all `workspaceSymbol`, which Grep on a distinct name already answers in one cheap call; these cards are small, edit 1 to 3 files and the names are distinctive. Not shown here: a cross-project rename, where `findReferences` would beat Grep's text matches.
4. **Correctness.** Every one of the 24 runs (3 cards, 4 modes, 2 reps) made edits of the right shape: A touches CardTravel, CardBranch and CardTravelTests and writes `root = true`; B changes both test files to use the fake clock; C adds `AllowedSideScrollers` and the test with the 2000-wide scroller. The Core.Tests build of A and B (rep 1, all four modes, 8 trees) compiled clean in 7; the `hint` run on A broke the build rule CMT001 (a comment in `CardTravel.cs`), a slip of the agent that is not about the server. Nobody judged the edits against the real commits line by line, and C's Desktop.Tests were not built.

## Recommendation

**Turn it off for all agents.** The plugin is now set `false` in `~/.claude/settings.json` (it was `true` with no server installed, so it did nothing until `csharp-ls` was installed for this trial; leaving it on now would add ~200 MB per agent and no saving). `csharp-ls` 0.28.0 stays installed.

To try it on purpose (a future refactor card touching many projects): start that one agent with `--settings` naming a file that holds `{"enabledPlugins":{"csharp-lsp@claude-plugins-official":true}}` and say in its prompt to load `LSP` via ToolSearch and use `findReferences`. That would be a profile setting in Darg (like `MCP: none`) and is not built: no change to Darg's code is needed because of this trial, and one isn't worth making until a case shows `findReferences` saving anything.

## What was changed

- `~/.claude/settings.json`: `csharp-lsp@claude-plugins-official` from `true` to `false`.
- Global dotnet tool `csharp-ls` 0.28.0 installed (0.29.0 and 0.30.0 don't install here).
- `tools/perf/lsp-trial.ps1` and `lsp-trial-all.ps1` (repeat a trial). Throwaway worktrees `trial-*` under `.claude/worktrees` and their branches are removed when the trial is done.
