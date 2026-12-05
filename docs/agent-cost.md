# What one agent costs, and how to run more of them (WOR-0292)

Measured 2026-12-04 on the PC (Ryzen 7 5800X, 16 threads, 32 GB, commit limit 44 GB), Claude Code 2.1.326, with
`pwsh -NoProfile -File tools/perf/agent-cost.ps1 -Turns` and `-HookBench`. The script starts N headless sessions the way
Darg starts an agent (`claude -p` over stream-json, `--strict-mcp-config`, the `initialize` control request, Haiku so a
turn costs little) in a folder under this repo, so the repo's CLAUDE.md loads as it does for a card agent, and counts
everything each session starts. Raw rows are in `.shots/agent-cost/*.json`. Two other card agents were building and
testing at the same time, so machine-wide numbers (the commit charge) are noisy; per-process numbers are not.

## The short answer

- **Memory is claude.exe, and nothing Darg sets makes it smaller.** A live session is 450 to 510 MB private
  (what counts against commit) and about 230 MB working set, idle or not, at 1, 5 or 12 sessions alike. Nothing is
  shared between sessions. 12 live agents are about 5.6 GB of commit. The only lever is having fewer of them alive:
  idle close (WOR-0209, already on at 10 minutes) and a start gate.
- **CPU is the person's hooks, not Claude.** A turn's own CPU in claude.exe is about 0.4 s; the hooks of that turn
  cost 4.1 s (10 PowerShell processes, each wrapped in two bash processes and a conhost). Every tool call adds 2 to 6
  more. Over a typical agent (28 tool calls, the median of this project's 87 saved agents) that is about 100
  PowerShell starts, 40 s or more of CPU, against 6 to 15 s that a live agent's claude.exe had used after 20 minutes.
  Each turn's end also starts 6 Stop hooks at once: the agent's process tree goes from ~300 MB to ~800 MB for a
  moment, so 12 agents ending turns together can ask for 6 GB more commit.
- **One host process for many sessions isn't on offer.** The Agent SDK starts one `claude` CLI process per session
  and says so ("One agent session maps to one subprocess",
  [Hosting the Agent SDK](https://code.claude.com/docs/en/agent-sdk/hosting.md)); Darg already talks to that same
  process over the same protocol, so the SDK would add a Node or Python layer and save nothing. `--bare` (no hooks,
  LSP, prefetches or CLAUDE.md discovery) reads only `ANTHROPIC_API_KEY`, never the subscription's OAuth, so it can't
  run Darg's agents.
- **The claude-draw shim is small.** Per agent: 2 processes (node, conhost), ~50 to 65 MB working set, ~30 MB
  private. WOR-0290 removes it: claude-draw's plugin `.mcp.json` now says `http`, and Darg writes the project's
  `mcp/<project>.json` from it as each session starts (checked: `workbench.json` turned to the HTTP entry a minute
  after the plugin's did), so new agents start no shim. Projects whose file hasn't been rewritten since still name
  `node mcp.js` until their next agent starts.

## Measured: per agent at 1, 5 and 12 at once

Variants: **today** is what a Darg agent was started with before WOR-0290 (claude-draw's stdio shim, the person's
hooks); **nomcp** drops the MCP server; **nohooks** drops the hooks (`--settings {"disableAllHooks": true}`, what a
profile's `Hooks: off` passes); **lean** drops both.

| variant | agents | processes each | working set each | private each | claude.exe private | ready (s, mean) | start CPU each | idle CPU, all |
|---|---|---|---|---|---|---|---|---|
| today   | 1  | 4 | 294 MB | 533 MB | 502 MB | 1.3 | 3.9 s | 0.7% |
| today   | 5  | 4 | 282 MB | 498 MB | 467 MB | 3.9 | 4.0 s | 2.8% |
| today   | 12 | 4 | 279 to 281 MB | 478 to 490 MB | 446 to 460 MB | 7.3 to 8.5 | 4.0 s (15.5 s once) | 9.5% |
| nomcp   | 1  | 2 | 230 MB | 491 MB | 489 MB | 1.8 | 3.2 s | 0.3% |
| nomcp   | 5  | 2 | 229 MB | 475 MB | 474 MB | 2.6 | 4.1 s | 3.2% |
| nomcp   | 12 | 2 | 221 MB | 454 MB | 453 MB | 6.4 | 3.4 s | 8.3% |
| nohooks | 1  | 4 | 303 MB | 545 MB | 514 MB | 0.8 | 1.4 s | 0.5% |
| nohooks | 5  | 4 | 298 MB | 508 MB | 477 MB | 1.0 | 2.0 s | 6.2% |
| nohooks | 12 | 4 | 284 MB | 485 MB | 454 MB | 3.0 | 2.5 s | 9.5% |
| lean    | 1  | 2 | 240 MB | 513 MB | 511 MB | 0.7 | 1.6 s | 0.4% |
| lean    | 5  | 2 | 234 MB | 477 MB | 475 MB | 1.2 | 1.7 s | 2.7% |
| lean    | 12 | 2 | 224 MB | 455 MB | 454 MB | 2.3 | 2.2 s | 9.5% |

"Idle CPU, all" is the share of one core the whole set used over 20 s with nothing to do: under 1% of a core per
session, which on 16 threads is nothing. "Ready" is from start to the `initialize` answer with all N started together.
The first today-at-12 run's 15.5 s of start CPU each didn't repeat (4.0 s the second time); both runs saw git and a
compiler server in the tree, which may have been the other agents' builds landing on reused process ids, so read
start CPU at 12 as rough. The first nomcp-at-12 run had no session answer within 60 s (each stuck near 240 MB, not
explained); the row above is a second run, which went normally. Claude Code itself runs git at start (`git.exe` and `git-remote-https.exe` show up in the
lean variant too, which has no hooks), about 3 git processes a session.

Turns, one session, Haiku, "Reply with only the word ok." then "Use the Read tool on small.txt, then reply ok":

| variant | turn | processes it started | claude.exe CPU | children's CPU | peak tree working set |
|---|---|---|---|---|---|
| today   | plain | 10 powershell, 20 bash, 11 conhost, 1 claude | 0.41 s | 4.14 s | 809 MB |
| today   | Read  | 12 powershell, 24 bash, 12 conhost, 1 git    | 0.38 s | 4.72 s | 844 MB |
| nomcp   | plain | 10 powershell, 20 bash, 10 conhost           | 0.36 s | 4.25 s | 771 MB |
| nohooks | plain | 1 conhost, 1 git                             | 0.45 s | 0.03 s | 327 MB |
| lean    | Read  | 1 git                                        | 0.25 s | 0.03 s | 253 MB |

The hooks per turn are the 4 UserPromptSubmit and 6 Stop hooks in `~/.claude/settings.json`; a Read adds the 2
PreToolUse hooks every tool gets. From the settings, an Edit or Write gets 6 (2 for every tool, 2 more before, 2
after) and a Bash call 4. The 5 SessionStart hooks run as a session starts and again on every resume. One plain turn
also started a child claude.exe once, not seen again or explained.

One hook, by itself (`-HookBench`, 10 runs each, `-Command exit` so only the start is measured):

| shape | CPU | wall | processes | peak |
|---|---|---|---|---|
| `bash -c "powershell.exe …"` (what Claude Code runs on Windows with Git Bash) | 0.23 s | 0.20 s | 4 | 87 MB |
| `powershell.exe …` started directly (a hook's exec form, `args`) | 0.22 s | 0.18 s | 2 | 70 MB |
| `pwsh …` (PowerShell 7) directly | 0.30 s | 0.23 s | 2 | 79 MB |
| `bash -c true` (the wrapper alone) | 0.03 s | 0.06 s | 2 | 14 MB |

So the bash wrapper is two processes but little CPU: the cost is starting PowerShell, about 0.22 s, and a real hook
script's own work brings it to about 0.4 s. Windows PowerShell 5.1 starts cheaper than PowerShell 7.

What a real agent does, from this project's 87 saved agents with tool steps: tool calls per agent median 28, mean
40, 90th percentile 101 (Bash 2352 of 3516 calls, PowerShell 434, Monitor 201, Read 169, Edit 119). Tool hooks alone
come to a median 94 hook processes an agent (mean 141), before the turns' 10 each and the session starts' 5.

## The options, ranked

Saving is for 12 agents at once unless said. Effort: S under a day, M a day or two, L more.

| # | option | saving | effort | notes |
|---|---|---|---|---|
| 1 | **Run each hook event's scripts in one PowerShell**, in exec form, and move the project-only hooks into their projects | hook processes per turn 10 to 2 (and 20 bash to 0); per tool call 2 to 1 (Edit 6 to 2); about 70% of hook CPU, so roughly half of all agent CPU; the turn-end burst ~500 MB to ~100 MB per agent (6 GB to ~1.2 GB at 12) | M | In `~/.claude`, so every session gains, not only Darg's. A dispatcher per event pipes the hook's JSON to each script in turn (`$json \| & $script`; check that a script's `exit` ends only that script and that scripts reading `[Console]::In` get the JSON too) and joins their answers; a blocking answer (exit 2, a deny) stops the rest. Two hooks run on every tool call or prompt in every project but matter in one project each (a Unity play-mode check; another project's baseline check): scope them with the hook's `if` field or the project's own settings. Hook edits go through `~/.claude/hooks/README.md` and the hook-validator. |
| 2 | **Hold new agents while commit is high** (a memory gate beside the count cap) | stops the failure, not the cost: the 2026-11-20 bluescreen came from commit running out; 12 agents are 5.6 GB plus their builds | S | `AgentCap` already holds agents as Pending and fills the line as others stop; add "commit over N% of the limit" as a reason to hold, as `tools/test.ps1` waits on `DARG_TEST_COMMIT_PCT`. Darg's own count cap (`maxAgents`) is set on one project (15) and nowhere else. |
| 3 | Idle close (WOR-0209, on, 10 min) | an idle agent drops from ~500 MB and 4 processes to nothing | done | There since WOR-0209 (`IdleClose`, `idleCloseMinutes` in `synced/settings.json`, Close idle in the Agents view); WOR-0291 put the minutes in Settings and the API. A shorter default trades memory for a resume (~1 to 4 s of CPU, the SessionStart hooks again). Fettle's spare session (WOR-0235) is one always-idle session by design. |
| 4 | claude-draw over HTTP (WOR-0290) | 24 processes and ~0.7 GB working set (~0.4 GB private) at 12 | S, in progress | Darg picks it up on its own (above). |
| 5 | `Hooks: off` for more profiles (WOR-0236, exists) | all hook CPU and the turn-end burst for those agents; start 2.5x faster | none | Loses the gates: the commit-footer check matters for agents that commit, the prose-question gate for any agent. Fine for Fettle chats and Haiku one-offs; option 1 makes it less needed. |
| 6 | HTTP hooks to one resident hook server | every hook process: ~0.4 s to the script's own work (milliseconds) | L | Claude Code takes `{"type": "http", "url": …}` hooks (POSTs the hook's JSON; seen in 2.1.326's settings schema). A long-lived PowerShell runspace host could run the existing scripts. Worth it only if option 1 isn't enough: a server that's down needs an answer for every gate. |
| 7 | Stagger a burst of starts | 12 at once are ready in 7 to 8.5 s each against 1.3 s alone; CPU per start about the same | S | Only matters for Work All / queues starting many; the cap's line already spaces them. Not worth a card yet. |
| 8 | One process for many sessions, `--bare`, the Agent SDK | none available | n/a | See above. |

An agent's own builds and test suites are measured in [agent-build-cost.md](agent-build-cost.md) (WOR-0299): a suite
peaks near 2 GB and a cold build near 1.8 GB, `tools/test.ps1`'s slots hold at 12 at once but a wait past 20 minutes
fails the run, and a third of agents' `dotnet` calls bypass them.

## The plan

1. Hooks: one dispatcher per event, in exec form, project-only hooks scoped (option 1, [WOR-0293](card:WOR-0293)). Done: see "After option 1" below. It is the biggest cut in CPU
   and in the turn-end memory burst, for Darg's agents and every other session alike.
2. A commit gate on starting agents (option 2, [WOR-0294](card:WOR-0294)), so a burst of starts waits rather than running the machine out of
   commit; with idle close already on, that bounds memory without picking a count per project.
3. WOR-0290 lands as it is; idle close (WOR-0209, with WOR-0291's setting) already gives idle agents' memory back.
4. Measure again with `tools/perf/agent-cost.ps1 -Turns` after 1 and 2. If hooks are still most of a turn's CPU,
   take option 6.

With 1 to 4 done, 12 agents cost about 5.4 GB of commit resident (claude.exe alone, which nothing here reduces),
about 1.2 GB more at worst as their turns end rather than 6 GB, and a turn's CPU falls from ~4.5 s to ~1.2 s plus
the tool hooks' halved share.

## After option 1: one PowerShell per hook event (2026-12-05, WOR-0293)

Done in `~/.claude`, so every session gains: each event in `settings.json` is now one handler in exec form
(`"command": "powershell.exe", "args": [..., "-File", "...hooks/dispatch.ps1", "<Event>"]`), which runs the scripts
`hooks/dispatch.json` lists for that event one after another in the same process. Each script still reads the payload
from `[Console]::In`, because the dispatcher points the process's standard input at a temp copy before each one. A
`Console.SetIn` reader was the first idea, and setting `[Console]::InputEncoding` throws it away; four hooks do that,
so the commit-footer gate would have read nothing and let everything through. A deny or an exit 2 stops the event.
Stop scripts that block have their reasons joined. The two hooks that matter in one project each run only there:
the Unity play-mode check only for edits under that project, and the other project's baseline check only when the
session's folder is in that project. Both are filters in the dispatcher's table, not settings of the project's own,
so they cost no process in their project either. PostToolUse's handler matches only the tools its scripts want,
so a Read or Bash starts nothing after the call.

Same command as above, `pwsh -NoProfile -File tools/perf/agent-cost.ps1 -Counts 1 -Variants today -Turns` (which now
also splits the children's CPU by program, `ChildCpuBy`), one session, Haiku. Before is the old settings, measured
the same morning:

| hooks | turn | processes it started | claude.exe CPU | children's CPU | of which powershell | peak tree working set |
|---|---|---|---|---|---|---|
| one PowerShell per script | plain | 10 powershell, 20 bash, 10 conhost | 0.69 s | 4.88 s | | 825 MB |
| one PowerShell per script | Read  | 12 powershell, 24 bash, 12 conhost, 1 git | 0.50 s | 5.94 s | | 880 MB |
| one per event, run 1 | plain | 2 powershell, 2 conhost | 0.50 s | 1.20 s | 1.16 s | 410 MB |
| one per event, run 2 | plain | 2 powershell, 2 conhost | 0.70 s | 1.31 s | 1.27 s | 419 MB |
| one per event, run 3 | plain | 2 powershell, 4 conhost, 3 git, 1 claude | 0.53 s | 1.70 s | 1.45 s | 411 MB |
| one per event, runs 1 to 3 | Read | 3 powershell, 3 to 7 conhost (git in run 3) | 0.38 to 0.53 s | 1.70 to 2.38 s | 1.66 to 2.19 s | 412 to 416 MB |

So a plain turn starts 2 PowerShell and no bash (was 10 and 20), its children's CPU falls from 4.9 s to 1.2 to 1.3 s,
and the turn-end peak falls from ~825 MB to ~415 MB. Run 3's 1.70 s includes 0.25 s of git and a child claude.exe
that Claude Code started itself (the "plain turn started a child claude.exe once" seen before); its PowerShell share
was 1.45 s. A session start costs 2.5 to 2.75 s of CPU, down from 4 to 4.45 s.

Where a dispatcher's ~0.5 to 0.65 s goes (`powershell.exe` 5.1, timed inside it): 0.22 to 0.3 s is PowerShell
starting, which nothing in the scripts changes; ~0.1 s is loading the cmdlets for JSON and files, paid once now
rather than once per script; the scripts themselves take 0.1 to 0.2 s. A bare `powershell -Command exit` is 0.24 s.
So two dispatchers a turn is close to the floor for PowerShell hooks; going lower means option 6 (a resident hook
server) or fewer events.

What it costs: the scripts of an event now run one after another, not side by side. Stop on a 17 MB, 736-line
transcript takes 0.9 s in all (the three transcript gates ~0.2 s each), against a 120 s handler timeout. A script
that hangs holds up the rest of its event, so the one that calls out to another program (herdr) runs last.

Checked through real `claude -p` sessions: a closing "Should I…?" is blocked by the Stop gate, a commit with a
`Co-Authored-By: Claude` footer is denied before it runs, an admitted mistake is flagged at Stop and the reminder
reaches the next prompt, and SessionStart and Stop still write the timer's file.

## Darg's own side: what it redoes per agent (2026-12-05, WOR-0314)

The sections above are claude.exe and the hooks. This one is Darg itself: what its process does again for every
agent, every turn or every file an agent writes, where it could share one result, cache it or batch it. Two sources:

- **A load test at 1, 5 and 10 agents**: `pwsh -File tools/perf/load.ps1 -Board <copy> -Cards n -Wait 70 -Seconds 50
  -Rate 5 -Touch -StallMs 100` with `DARG_PERF_SECONDS=10`, on a copy of this project's boards (395 cards; one board's
  12 cards set to Backlog with their blockers taken out so they start). Fake agents (`fake_claude.py`, 5 events a
  second, each rewriting its card) on Full sweep, so each card's Engineer turn ends and its QA stage starts. A fake
  agent streams far faster than a real one, so per-event costs are an upper bound; start and turn-end costs are real.
  Raw logs in `.shots/wor-0314/`. Other agents were building at the time (the D: drive's queue was at 4 to 10, busy 100%).
- **Real use**: `python tools/perf/by-agents.py` (new) reads the instance's `perf.log` and `agents.log` and sums
  Darg's minutes by how many agents did something in each: 5,231 minutes from 2026-12-02 to 12-05.

### Measured

Load test (fake agents):

| | 1 agent | 5 agents | 10 agents |
|---|---|---|---|
| UI frozen by one Work on N (stall) | 377 ms | 1,386 ms | 2,754 ms |
| of which `Agents.Start`, per agent | 96 ms | 109 ms | 131 ms |
| of which `Board.Reload (click)` | 99 ms (x2) | 270 ms (x6) | 386 ms (x11) |
| of which `BoardStore.Move` | under 10 ms | 31 ms (x5) | 343 ms (x10) |
| UI frozen when the Engineer turns end and the QA stages start together | 102 ms (1 start) | (turns ended apart) | 4,230 ms (8 at once: 360 ms each, `Agents.Start` 220 ms each) |
| Darg CPU while agents stream | 0.25 cores | 0.35 cores | 0.42 cores |
| `Watch.Agents` events in the 10 s of turn ends | 20 | | 144 |

Real use (`by-agents.py`, per minute):

| agents active | minutes | Darg CPU | GC paused | UI held | `Board.Reload` time / passes | `Agent.Save` calls | `Watch.Agents` events | `Usage.Refresh` |
|---|---|---|---|---|---|---|---|---|
| 0 | 3,995 | 0.18 cores | 63 ms | 0.10 s | 1 ms / 0.1 | 0.1 | 0.7 | 3.3 |
| 1 | 403 | 0.27 | 94 ms | 0.62 s | 7 ms / 0.3 | 0.2 | 2.7 | 3.4 |
| 4 to 6 | 255 | 0.34 | 230 ms | 2.00 s | 79 ms / 1.9 | 0.8 | 11.4 | 6.2 |
| 7 to 10 | 107 | 0.34 | 278 ms | 2.85 s | 170 ms / 1.9 | 1.4 | 13.6 | 8.9 |
| 11+ | 30 | 0.36 | 398 ms | 2.83 s | 76 ms / 3.4 | 4.1 | 25.7 | 15.7 |

So Darg's CPU barely moves with the count (a third of a core at 10), but **the UI thread is held 4 to 5 times as
long at 4 or more agents as at 1**, and GC pauses triple. The held time is not steady streaming (a tool result costs
the UI about 0.4 ms) but bursts: starting agents, and turns ending together. That is where the per-agent waste is.

Sizes behind the reads, this project: 395 card files (2.1 MB), 111 saved `agent.json` (5.6 MB), `~/.claude.json`
226 KB, the agents' conversation copies 159 MB (193 files, the largest 4.4 MB).

### What repeats, and what it costs

Ranked by what it costs at 10 agents.

1. **Starting N agents is N separate starts, all on the UI thread.** Work on N moves each card (`BoardStore.Move`),
   reloads the board on the UI thread after each (`Board.Reload (click)`: 11 reloads for 10 cards, each reading the
   whole board), then `Agents.Start` for each. Inside every start: `CheckDisk` and `ArtifactArgs` each block the UI
   up to 150 ms on a pool read (`UiIo.Within`), `McpServers.LaunchArgs` parses `~/.claude.json`, every repo's
   `.mcp.json` and settings files, `installed_plugins.json` and every plugin manifest in `~/.claude/skills`, and
   rewrites `mcp/<project>.json`, all to get the same answer as the last agent, and the process is spawned from the UI
   thread (`AgentSession.Start`). Measured: 2.75 s frozen for 10, linear in N. The same path runs for a flow's next
   stage, so turns ending together freeze it the same way (4.2 s for 8).
2. **A Haiku `claude -p` per agent to pick its model.** 180 of 223 recent starts asked Haiku (mean 7.8 to 8.4 s, a
   whole claude start with ~4,300 tokens, another ~500 MB process while it runs). WOR-0233 hides the wait, not the
   process. Not cached: a card's rework and QA rounds ask again about the same text. A chat start adds a second Haiku
   process for its title (`ChatTitle`).
3. **Every agent save makes Darg re-read every saved agent.** An agent saves 3 to 6 times a turn (turn start, session
   started, turn end, exit, picks, notes), and each save is a whole-record JSON write. The store watcher (`WatchStore`)
   can't tell Darg's own write from another machine's, so 400 ms later `AgentStore.List` reads and parses all 111
   `agent.json` files (5.6 MB, ~50 ms) and rebuilds the view model of any whose `Updated` moved. 144 watcher events in
   the 10 s when 9 turns ended; 26 a minute at 11+ agents in real use.
4. **Each board pass reads every card file, and several things do their own full read besides.** `ProjectBoards.Read`
   loads all 395 cards with no parse cache, on every change in any board folder (agents edit cards all the time).
   Real use: 7 ms a minute at 1 agent, 170 ms at 7 to 10. On top: `Queues.Look` does its own `CardIndex.Read` on every
   pass and every 3 s while a queue runs; `StartQueued` does a `CardIndex.Find` on the UI thread per queued start;
   `CardBranchOf` reads every board at every card agent's turn end (`CarryBranch`) and resume; `CleanWorktrees` and the
   API's `cards` / `card` (on the UI thread) read them again; `SyncDecisions` reads every attention card's file on the
   UI thread each pass. A column change an agent makes costs two passes: `MovedWatch` writes the card during the read.
5. **Every agent state change fans out unbatched.** `Wire` runs, per State / Background / TurnFailed change:
   `Fill()` (which re-checks disk space with a 150 ms UI wait, though a 30 s timer already keeps that reading),
   `Board.CardAgentChanged` → `MarkNeeds` (every card on every tab × a linear scan of agents) plus a scan of every card
   for a `Blocked` line, `Queues.AgentChanged` (another full read while a queue runs), and for a QA or Improve agent
   `Board.ReloadAll()` on every state change rather than at its end. `StatesChanged` is the one already coalesced.
6. **The whole conversation is copied after every turn.** `SessionCarry.Keep` copies the full `.jsonl` (up to 4.4 MB)
   into the agent's `session/` at every turn end, limit stop and exit, through one global queue, so 10 agents' copies
   wait on each other. On a project whose `.darg` is on its `darg` branch, each copy is a new blob that auto-sync
   commits and pushes: a 4 MB conversation over 20 turns is 20 near-identical 1 to 4 MB blobs.
7. **Card branch git work at every card agent's turn end.** `CardTravel.AfterTurn`: `git status --untracked-files=all`
   in the worktree, `rev-parse`, `rev-list --count`, and with commits `remote`, `config`, `remote get-url` and a push;
   3 to 7 git processes per agent per turn, plus the full board read of item 4, even when the turn made no commit.
8. **Small files rewritten in full several times a turn.** `running-agents.json` and `was-running.json` are both
   rewritten on every Running/Idle flip (4 writes per agent per turn); `usage.json` is written synchronously on every
   `rate_limit_event`, from each agent's own reader thread with no temp file, so 10 agents race on it (and
   `Usage.Refresh` runs 9 to 16 times a minute at 7+ agents); `agents.log` opens and closes the file and works out the
   instance folder for every line.

Already shared or batched, so no action: the leftover-process watcher (`ChildProcesses`, one 300 ms snapshot for all
sessions), streamed text (`StreamInbox`, merged every 40 ms), agent file writes (latest per agent wins), the token
ledger, GitHub visibility (kept 10 min), blockers' lookup (`BlockIndex`, from the pass), plans and reports (stamp
caches). File watchers are per project or per shown board, never per agent. The briefing and system prompt are
constant strings, built per start but trivially.

### Fixes, ranked by saving against effort

| # | fix | saving at 10 agents | effort | card |
|---|---|---|---|---|
| 1 | Batch Work on N and a flow's stage starts: move every card, then one board read; do a start's file work (disk check, artifact folders, MCP args, the spawn) off the UI thread | the 2.75 s and 4.2 s freezes to under 0.3 s | M | [WOR-0318](card:WOR-0318) |
| 2 | Cache `McpServers.LaunchArgs` by the stamps of the files it reads; write `mcp/<project>.json` only when it differs | ~10 file reads and a parse of `~/.claude.json` per start to a stat each | S | [WOR-0319](card:WOR-0319) |
| 3 | Don't re-read the agent store on Darg's own saves (know its writes, as `ProjectFile.TakeWritten` does); read only changed records | all of item 3: ~5.6 MB parsed per save burst to nothing | S | [WOR-0320](card:WOR-0320) |
| 4 | Cache the profile pick per card text, purpose and profiles.md stamp | a claude process and ~4,300 tokens per rework/QA round of a card | S | [WOR-0321](card:WOR-0321) |
| 5 | Coalesce `CardAgentChanged`'s work into one posted pass per dispatcher turn, `Fill` reuse the timer's disk reading, QA/Improve reload only on their end | the per-event O(cards × agents) walks and 150 ms UI waits | S | [WOR-0322](card:WOR-0322) |
| 6 | Parse cache for card files (mtime and length) under `ProjectBoards.Read`, and let `Queues.Look`, `StartQueued`, `CardBranchOf`, `CleanWorktrees`, the API and `SyncDecisions` answer from the last pass; `MovedWatch` not cause a second pass | each pass reads only changed cards; 5 extra full reads gone | M | [WOR-0323](card:WOR-0323) |
| 7 | Copy only what a conversation grew by since the last copy (append the tail), and keep `session/` out of every-turn commits | up to 4 MB copied per agent per turn to the turn's few KB | S to M | [WOR-0324](card:WOR-0324) |
| 8 | Skip `CardTravel.AfterTurn`'s git when the branch's ref hasn't moved since the last look | 3 to 7 git processes per agent per turn to a file read when nothing was committed | S | [WOR-0325](card:WOR-0325) |
| 9 | Write `running-agents.json` / `was-running.json` / `usage.json` once per change burst, from one thread, through a temp file | 4+ writes per agent per turn to ~1; no torn `usage.json` | S | [WOR-0326](card:WOR-0326) |
| — | `agents.log` line batching, `ChildProcesses`' per-group set | a few ms | — | not worth a card |

Order to take them: 1 and 2 together (the start path), then 3 and 5 (the turn-end burst), then 4, 6, 7, 8, 9. Measure
again with the same load test and `by-agents.py`; WOR-0315 (how many agents Darg can run before something breaks)
reads the same numbers.
