# What one agent costs, and how to run more of them (WOR-0292)

Measured 2026-12-04 on the PC (Ryzen 7 5800X, 16 threads, 32 GB, commit limit 44 GB), Claude Code 2.1.326, with
`pwsh -NoProfile -File tools/perf/agent-cost.ps1 -Turns` and `-HookBench`. The script starts N headless sessions the way
Darg starts an agent (`claude -p` over stream-json, `--strict-mcp-config`, the `initialize` control request, Haiku so a
turn costs little) in a folder under this repo, so the repo's CLAUDE.md loads as it does for a card agent, and counts
everything each session starts. Raw rows are in `.shots/agent-cost/*.json`. Two other card agents were building and
testing at the same time, so machine-wide numbers (the commit charge) are noisy; per-process numbers are not.

## The short answer

- **How many at once (WOR-0315, below):** before WOR-0331, 8 agents at work across the instance. Past that Darg's own thread pool
  is full (each agent holds two pool threads reading its pipes), so the API stops answering and every start and turn
  end freezes the UI. With that fixed (WOR-0331), memory sets the ceiling at about 15 working agents on this PC, and
  the memory hold already makes the rest wait.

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

### Lean against default: start-up time (WOR-0471, follow-up to WOR-0467)

One default agent against one lean one, on a real Claude Code 2.1.326 session (Haiku, "Reply with only the word ok."),
started the way Darg starts an agent, in this repo's folder (the same project for both), with two MCP servers ticked:
`forge` (a stdio server, which connected) and `claude-draw` (http, which failed: its daemon was down, so it cost a
refused connection rather than a loaded server). **Default** passes the ticked set (`--mcp-config`) and the person's hooks;
**lean** is what a profile with `MCP: none` and `Hooks: off` passes: `--strict-mcp-config` naming nothing, and
`--settings {"disableAllHooks": true}`. Seconds from the process start, 7 pairs run alternately by
`pwsh -File tools/perf/lean-vs-default.ps1 -Cwd <repo> -McpConfig <file> -Runs 7`:

| | to `system init` | to first reply |
|---|---|---|
| default, median | 10.4 s (2.8 to 24.6) | 11.2 s (3.7 to 25.6) |
| lean, median | 2.9 s (1.0 to 7.3) | 2.8 s (1.8 to 87.5) |
| default, best run | 2.8 s | 3.7 s |
| lean, best run | 1.0 s | 1.8 s |

**Read this as direction, not as figures.** The PC was running several test suites and builds from other agents the
whole time, so the spread is wide (the table above's 1 to 12 sessions rows were taken on a quieter machine). Of the 14
sessions, one default run (no `init` in 90 s) and one lean run (no reply) gave nothing, which the medians leave out, and
one lean run took 87.5 s to its reply after an `init` at 4.6 s. The medians are over the runs that answered. What holds in
nearly every pair: the lean agent reached `init` sooner in 5 of the 6 pairs where both did (the sixth, 2.84 against
2.86 s, was a tie), and its median is 3.6 times shorter. The best runs, the nearest to an unloaded machine, say the same:
1.8 s less to `init`, 1.9 s less to the first reply.

This times the flags, not Darg: a profile can't yet name `MCP: none` (WOR-0467 is adding the key), so the
`agents.log` route (`tools/perf/agents.ps1` on an agent Darg started on such a profile) waits on it. Once it lands, the
same comparison through Darg is one lean agent and one default agent and `agents.ps1 -Turns`; the `init` and `first
reply` lines there are what to compare.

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
agent, every turn or every file an agent writes, where it could share one result, cache it or batch it. Three sources:

- **A load test at 1, 5 and 10 agents, run four times** (once by hand with `load.ps1`, then three times with
  `tools/perf/per-agent-counts.ps1`, new). Fake agents (`fake_claude.py`, 5 events a second, each rewriting its card)
  work cards of a copy of this project's boards (395 cards; one board's 12 cards set to Backlog with their blockers
  taken out, so they start) on the Full sweep flow, so each Engineer turn ends and its QA stage starts. Beside each run
  the script counts every git process Darg starts (a `git.exe` shim first on PATH logs each call), every write to
  `running-agents.json`, `was-running.json`, `usage.json` and `agent.json` and every conversation copy (a
  FileSystemWatcher on the instance, one write per temp file created, since Darg writes these through a temp file and
  a rename; no watcher overflowed), and samples Darg's process each second. `-Branches` gives each card a branch with
  an unpushed commit and its worktree, as a real card agent leaves them, so the turn-end git runs in full. A fake
  agent streams far faster than a real one, so per-event costs are an upper bound; start and turn-end costs are real.
- **Real use**: `python tools/perf/by-agents.py` (new) reads the instance's `perf.log` and `agents.log` and sums
  Darg's minutes by how many agents did something in each, with agent starts, turn ends and Haiku picks per minute:
  5,271 minutes from 2026-12-02 to 12-05.
- **A sync probe** for the conversation copies: a throwaway xunit test (not committed) on the tests' `TwoMachines`
  set-up ran `SessionCarry.Keep` and `SyncRound.Run` for three turns of a 1 MB conversation growing 10 KB a turn.

**The machine wasn't quiet.** 15 to 18 other Claude sessions and their builds and test suites ran throughout (disk
busy 12% to 420% and CPU 29% to 100% in the 2 s before each run; the scripts record it). I couldn't stop them, so
each count ran three or four times and the tables give the range. Counts (git processes, writes, copies) don't depend on load;
freeze lengths do, and swing by up to 2x between runs.

To run it again: `dotnet build`, then make the board copy (copy `.darg/tasks`, set one board's cards to
`- **Status:** Backlog` and drop their `Blocked` lines), then
`pwsh -NoProfile -File tools/perf/per-agent-counts.ps1 -Counts 1,5,10 -Branches -Board <copy> -Out <folder>`
and `python tools/perf/by-agents.py`. The three scripted runs' raw files (each run's `summary.txt`, and per count
`perf.log`, `agents.log`, `stalls.log`, load output and git log) are in the main checkout's
`.shots/wor-0314/run1` to `run3` (ignored, so on this machine only). The first run by hand wasn't kept; its freeze
times are in the two freeze rows' ranges below, and every other row is from the three scripted runs. Run 1 counted
file writes before the counter was right (it took writes less than 50 ms apart as one), so its write counts are left
out; its git count is the without-branches figure.

### Measured

Load test, per run (ranges over the runs):

| | 1 agent | 5 agents | 10 agents |
|---|---|---|---|
| UI frozen by one Work on N | under 100 to 377 ms | 932 to 2,093 ms | 2,421 to 5,465 ms |
| UI frozen by the worst burst of turns ending and QA stages starting | 102 to 284 ms | 1,363 to 3,565 ms | 3,232 to 5,353 ms |
| UI held in all, over the ~1.4 min run | 0.5 to 1.1 s | 2.1 to 4.3 s | 7.2 to 12.8 s |
| Darg CPU, mean | 0.39 to 0.41 cores | 0.50 to 0.54 | 0.52 to 0.87 |
| GC paused in all | 269 to 346 ms | 506 to 765 ms | 633 to 912 ms |
| Darg working set, peak | 300 to 305 MB | 328 to 334 MB | 365 to 368 MB |
| Darg private bytes, peak | 528 to 549 MB | 562 to 589 MB | 567 to 621 MB |
| Darg threads / handles, peak | 105 to 111 / 1,368 to 1,413 | 115 to 120 / 1,500 to 1,522 | 134 to 145 / 1,653 to 1,729 |
| child processes, peak (the agents themselves: `claude.cmd` and python each) | 3 to 4 | 11 to 13 | 21 to 28 |
| git processes Darg started, with branches (without) | 6 (4) | 22 to 25 (6) | 47 to 50 (11) |
| `running-agents.json` writes | 4 | 23 to 25 | 50 |
| `agent.json` writes | 6 to 9 | 26 | 62 to 65 |
| conversation copies (KB copied) | 1 (8) | 5 (44) | 10 (87) |
| `Watch.Agents` events | 16 to 20 | 32 to 88 | 44 to 224 |

Each fake agent had one turn end in the run, so per agent per turn: **5 git processes** (`status`, `rev-parse`,
`rev-list`, `remote`, `config`; with no branch only the `rev-parse`; with commits and a remote, add `remote get-url`,
`gh repo view` and a push), **5 `running-agents.json` writes**, **6 to 6.5 `agent.json` writes**, **1 conversation
copy**. They scale exactly with the count. `was-running.json` (deleted while empty) and `usage.json` (fake agents
send no usage windows) had no writes here; `usage.json` is counted from real use below. Darg's own memory, threads
and handles grow a little with the count (about +6 MB working set, +3 threads, +30 handles per agent): the streams,
transcripts and sessions it holds. They aren't a scaling problem.

Real use (`by-agents.py`, per minute):

| agents active | minutes | Darg CPU | working set | GC paused | UI held | agent starts | turn ends | Haiku picks (s of Haiku process) | `Board.Reload` time / passes | `Agent.Save` | `Watch.Agents` | `usage.json` writes (`UsageLimited`) |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 0 | 3,995 | 0.18 cores | 544 MB | 63 ms | 0.10 s | 0 | 0 | 0 (0) | 1 ms / 0.1 | 0.1 | 0.7 | 0.3 |
| 1 | 405 | 0.28 | 641 MB | 95 ms | 0.61 s | 0.01 | 0.26 | 0 (0.1 s) | 7 ms / 0.3 | 0.2 | 2.7 | 0.4 |
| 4 to 6 | 271 | 0.34 | 638 MB | 227 ms | 1.89 s | 0.34 | 1.42 | 0.21 (1.1 s) | 79 ms / 1.9 | 0.8 | 11.4 | 2.9 |
| 7 to 10 | 111 | 0.34 | 614 MB | 274 ms | 2.76 s | 0.65 | 1.71 | 0.45 (3.8 s) | 170 ms / 1.9 (before the card file cache; 44 ms / 1.6 with it, below) | 1.4 | 13.6 | 5.4 |
| 11+ | 30 | 0.36 | 564 MB | 398 ms | 2.83 s | 1.82 | 2.59 | 1.66 (22.1 s) | 76 ms / 3.4 | 4.1 | 25.7 | 8.4 |

So Darg's CPU barely moves with the count (a third of a core at 10), and its working set in real use is set by what
it has loaded, not by how many agents run. **The UI thread is held 4 to 5 times as long at 4 or more agents as at
1, and GC pauses triple.** The held time comes in bursts (starting agents, turns ending together), not from steady
streaming (a tool result costs the UI about 0.4 ms).

Sizes behind the reads, this project: 395 card files (2.1 MB), 111 saved `agent.json` (5.6 MB), `~/.claude.json`
226 KB, 99 conversation copies (mean 1.56 MB, median 1.29 MB, the largest 4.3 MB).

### What repeats, and what it costs

Ranked by what it costs at 10 agents.

1. **Starting N agents is N separate starts, all on the UI thread.** Work on N moves each card (`BoardStore.Move`),
   reloads the board on the UI thread after each (`Board.Reload (click)`: 11 reloads for 10 cards, each reading the
   whole board), then `Agents.Start` for each (96 ms each at 1 agent, 131 ms at 10). Inside every start: `CheckDisk`
   and `ArtifactArgs` each block the UI up to 150 ms on a pool read (`UiIo.Within`), `McpServers.LaunchArgs` parses
   `~/.claude.json`, every repo's `.mcp.json` and settings files, `installed_plugins.json` and every plugin manifest in
   `~/.claude/skills` and rewrites `mcp/<project>.json`, all to get the same answer as the last agent, and the process
   is spawned from the UI thread (`AgentSession.Start`). Measured: frozen under 0.4 s at 1, 0.9 to 2.1 s at 5, 2.4 to
   5.5 s at 10. The same path runs for a flow's next stage, so turns ending together freeze it the same way (0.1 to
   0.3 s, 1.4 to 3.6 s, 3.2 to 5.4 s).
   **Fixed in WOR-0318 (2026-12-06):** Work on N moves every card first (on the pool), then starts the agents a
   short real pause apart (a low-priority post kept the message queue busy, which starved the window's timers), redraws
   the rows once and reads the boards in one pass. A start does no disk work on the UI thread: free space comes from
   the last reading (read again on the pool), the artifacts folder, mistake log and repos are found once per project
   (the repos looked at again on the pool), its folders are made and its MCP flags worked out on the pool and its
   first session waits for them, its default-model label is kept per folder (`AgentChoices.DefaultModelKept`), and
   `AgentStore.SaveLater` leaves the path tokens to the writer (they stat instance.json and every repo; WOR-0349's
   find), which also deletes a folder outside its lock. Measured on a machine with the D: drive 100% busy and commit near
   90% (`load.ps1` now turns the memory hold off and clears the agents a killed run left, or nothing started): Work on
   2,166 ms frozen before, the worst stall 273 to 310 ms in the last three runs (none over 250 ms in one), Darg's own
   code under 10 ms of it, the rest the board's pass landing and layout; ten QA stages starting together 4,098 ms
   before, 5 to 36 ms after. A frame with no work of Darg's took up to 357 ms on that machine at the time.
   QA then measured Work on at 384 to 430 ms: the batch's one redraw laid ten new tiles out in one frame (a moved card
   gets a new tile). So that redraw is spread (`BoardViewModel.Spread`): each list takes at most `SpreadPerFrame` (3) new
   tiles a frame, and the rows are drawn again from memory, `FramePause` (1 ms) apart, until all are in; work-on answers
   once they are. On a machine at 92% commit and 605% disk time the worst Work on stall was then 202 to 453 ms over six
   runs (four under 300 ms), and a 20 ms pause measured worse (227 to 714 ms) while the load rose: the setting is to be
   tuned again on a quiet machine.
   On 2026-12-07 `load.ps1 -Quiet` waited 90 minutes (01:05 to 02:35) and the machine never went quiet: commit 84 to
   95%, D: 98 to 100% busy, 23 to 30 claude processes. Three runs taken anyway (`-StartWait`, new, since Darg's API took
   over the old 30 s to come up): the stalls with Darg's code in them never reached 300 ms (Work on 286, 210 and 156 ms;
   turns ending and their next agents starting 103 to 120 ms), but two runs each had one stall with no Darg code in it:
   4,546 ms with the UI thread in Avalonia's paint waiting on the compositor, and 9,160 ms with no stack at all, while D:
   had a queue of 3 to 20 and 966 to 1,820 page reads a second. Work on took 26 s, 86 s and 139 s to answer. Those
   two stalls are the machine paging, and no change in Darg will show under 300 ms there.
   **Re-measured on a quiet machine (WOR-0362, measured 2026-12-16):** `load.ps1 -Cards 10 -Quiet [-Qa]` (`-Qa` is new: the ten
   cards are put in QA Ready and `qa-all` is pressed, so ten QA stages start together), `-StallMs 50`, each run's
   load recorded by load.ps1 before it. Every run was "quiet": commit 50 to 55%, busiest disk 0 to 39% busy, 3 to 5
   claude processes. Work on, five runs at 200 ms, wrote no stall; Work on and QA stages at 50 ms:

   | Phase | Run | Commit | Busiest disk | Answered in | Worst stall |
   |---|---|---|---|---|---|
   | Work on, before | 1 to 5 | 52 to 55% | 1 to 34% | 445 to 493 ms | 165, 127, 160, 198, 128 ms |
   | QA, before | 1 to 5 | 51 to 53% | 1% | 198 to 224 ms | 381, 315, 309, 321, 293 ms (and 301 in a sixth) |
   | QA, after | 1 | 53% | 18% | 444 ms | 267 ms |
   | QA, after | 2 | 52% | 1% | 456 ms | 187 ms |
   | QA, after | 3 | 51% | 0% | 426 ms | 258 ms |
   | QA, after | 4 | 51% | 1% | 442 ms | 190 ms |
   | QA, after | 5 | 51% | 1% | 437 ms | 196 ms |
   | Work on, after | 1 | 51% | 1% | 491 ms | 145 ms |
   | Work on, after | 2 | 50% | 29% | 447 ms | 171 ms |
   | Work on, after | 3 | 50% | 1% | 453 ms | 172 ms |
   | Work on, after | 4 | 50% | 27% | 486 ms | 210 ms |
   | Work on, after | 5 | 50% | 1% | 463 ms | 142 ms |

   Work on needed nothing. QA did: ten QA stages started in one loop (`StartBulkNow`'s QA branch) with no pause between
   starts and a read of every board per start (`ReloadAll` read the boards each time, 7 passes inside one 320 ms stall,
   11 board redraws), 293 to 381 ms on a quiet machine, against WOR-0318's 5 to 36 ms, a figure I can't reproduce
   (how it started its QA stages isn't recorded). Fixed: QA Run All and Improve All now start as Work on does (`FramePause`
   between starts, `_batching` so nothing redraws or reads per start, one pass at the end through `Spread`), and
   `ReloadAll` does nothing while a batch starts. QA then 187 to 267 ms. `SpreadPerFrame` 3 and `FramePause` 1 ms
   stay: set from these runs, none of which has a stall over 300 ms after the change.
2. **A Haiku `claude -p` per agent to pick its model.** 180 of 223 recent starts asked Haiku, a whole claude start
   (mean 7.8 to 8.4 s, ~4,300 tokens, a session's ~450 to 510 MB of commit while it runs). Real use: none a minute at 1
   agent, 0.21 at 4 to 6, 0.45 at 7 to 10 and 1.66 at 11+, which is 22 s of Haiku process a minute at 11+: on average
   a third of an extra claude process alive, half a GB of commit at each pick's peak. WOR-0233 hides the wait, not the
   process. Not cached: a card's rework and QA rounds ask again about the same text. A chat start adds a second Haiku
   process for its title (`ChatTitle`). (The load test has no profiles.md, so no picks there.)
3. **Every agent save makes Darg re-read every saved agent.** An agent writes its whole `agent.json` 6 to 6.5 times
   a turn (measured: 6 to 9 at 1 agent, 26 at 5, 62 to 65 at 10). The store watcher (`WatchStore`) can't tell Darg's
   own write from another machine's, so 400 ms later `AgentStore.List` reads and parses all 111 `agent.json` files
   (5.6 MB, ~50 ms) and rebuilds the view model of any whose `Updated` moved. `Watch.Agents`: 16 to 20 events a run at
   1 agent, up to 224 at 10; in real use 2.7 a minute at 1 agent, 13.6 at 7 to 10, 25.7 at 11+.
4. **Each board pass reads every card file, and several things do their own full read besides.** `ProjectBoards.Read`
   loads all 395 cards with no parse cache, on every change in any board folder (agents edit cards all the time).
   Real use: 7 ms a minute at 1 agent, 79 ms at 4 to 6, 170 ms at 7 to 10. **Settled on 2026-12-13 (WOR-0352), with the cache
   installed:** the installed copy was built on 2026-12-12 00:08 (`945a59c`, which holds the cache's `19cc2d1`), so
   `by-agents.py --since "2026-12-12 00:10"` sees only that build: 67 minutes at 7 to 10 agents give `Board.Reload`
   **44 ms / 1.6 passes a minute** (was 170 / 1.9; 4 to 6: 33 ms, was 79; 11+: 54 ms / 2.2, was 76), plus `Board.Reload (click)`
   146 ms / 0.3 (the person's own clicks, not in the 170). Wider windows mix in builds from before the cache:
   `--since "2026-12-07 00:00"` gives 134 ms at 7 to 10, and the figure below this one (182 ms) was that mix, 12-07 to 12-12.
   Time in a pass is now about 28 ms, not 90; what remains in the UI-held time is elsewhere (`BoardStore.Move`, 3.3 s a minute
   at 7 to 10, and turn ends), not in reading cards. **Earlier, mixed-build measure with the card file cache
   (WOR-0352, measured on 2026-12-12):** `by-agents.py --since "2026-12-07 00:00"` (perf.old.log and perf.log, 121 minutes at 7 to
   10 agents) gives `Board.Reload` 182 ms / 1.0 calls a minute at 7 to 10, 84 ms at 11+, 32 at 4 to 6: **not lower
   than 170 ms**. The mean hides the cause. Over the 230 minutes since 12-07 that list `Board.Reload`, the median
   call is 57 ms and the median minute has 2 calls; the mean is 118 ms a call because 12 minutes (5%) hold 39% of
   all the time (up to 4 s a call), and each of them is a minute the UI was held 2 to 44 s in many stalls with GC
   pauses of 0.2 to 2 s. So the time is the UI thread being starved (memory load, GC, other agents' work) while a
   pass runs, not the read: a quiet minute with 26 passes took 255 ms (10 ms a pass, 18:35 on 12-12). The 7 to 10
   row is also a small sample, and the installed copy's build at the time can't be told from the logs (perf.log
   records no commit), so no clean before/after exists; the cache itself is only measured synthetically (35 to 6 ms,
   52 to 19 ms after one change). Fix to look for next: the stalls, not the card read. On top: `Queues.Look` does its own
   `CardIndex.Read` on every pass and every 3 s while a queue runs; `StartQueued` does a `CardIndex.Find` on the UI
   thread per queued start; `CardBranchOf` reads every board at every card agent's turn end (`CarryBranch`) and
   resume; `CleanWorktrees` and the API's `cards` / `card` (on the UI thread) read them again; `SyncDecisions` reads
   every attention card's file on the UI thread each pass. A column change an agent makes costs two passes:
   `MovedWatch` writes the card during the read.
5. **Every agent state change fans out unbatched.** `Wire` runs, per State / Background / TurnFailed change:
   `Fill()` (which re-checks disk space with a 150 ms UI wait, though a 30 s timer already keeps that reading),
   `Board.CardAgentChanged` → `MarkNeeds` (every card on every tab × a linear scan of agents) plus a scan of every card
   for a `Blocked` line, `Queues.AgentChanged` (another full read while a queue runs), and for a QA or Improve agent
   `Board.ReloadAll()` on every state change rather than at its end. `StatesChanged` is the one already coalesced. Its
   cost is inside the turn-end freezes of item 1's second figure (1.4 to 3.6 s at 5, 3.2 to 5.4 s at 10), which the
   stall log splits into `TurnFinished` (~360 ms per turn end at 10) and the starts it sets off.
6. **Card branch git work at every card agent's turn end.** `CardTravel.AfterTurn`: measured **5 git processes per
   card agent per turn** (`status --untracked-files=all` 100 ms, `rev-parse`, `rev-list --count`, `remote`, `config`
   ~40 ms each: ~270 ms of process starts) even when the turn committed nothing, plus the full board read of item 4;
   with commits and a remote, a push, `remote get-url` and `gh repo view` more. Load test: 6, 22 to 25 and 47 to 50
   git processes at 1, 5 and 10 agents. From real turn ends that is about 1.3 a minute at 1 agent, 7 at 4 to 6, 8.6
   at 7 to 10 and 13 at 11+ (an upper bound: chats have no branch). Off the UI thread, so it costs process starts and
   disk, not freezes.
7. **Small files rewritten in full several times a turn.** Measured: `running-agents.json` 5 writes per agent per turn
   (4 at 1 agent, 23 to 25 at 5, 50 at 10), each with `was-running.json` too whenever it isn't empty. `usage.json` is
   written in place on every `rate_limit_event`, from each agent's own reader thread with no temp file, so agents race
   on it: 0.4 writes a minute at 1 agent, 2.9 at 4 to 6, 5.4 at 7 to 10, 8.4 at 11+ (`UsageLimited` events, one write
   each). Each write is a few KB, so this is a correctness risk (a torn `usage.json`) more than a cost.
8. **The whole conversation is copied after every turn.** `SessionCarry.Keep` copies the full `.jsonl` into the
   agent's `session/` at every turn end, limit stop and exit, through one global queue. Measured: one copy per turn
   end (1, 5 and 10 at 1, 5 and 10 agents); copying the largest (4.3 MB) takes 45 ms, so locally the queue is busy a
   second or two a minute at most. From real turn ends and the copies' sizes (a copy is on average about half the
   final 1.56 MB, if a conversation grows evenly): about 0.2 MB copied a minute at 1 agent, 1.1 MB at 4 to 6, 1.4 MB
   at 7 to 10, 2.1 MB at 11+. **The cost that matters is in sync, and the probe confirmed it:** on a project whose
   `.darg` is on its `darg` branch, each turn's copy is committed and pushed as a new whole blob (three turns of a 1 MB
   conversation: three commits holding 1,000,000, 1,010,000 and 1,020,000-byte blobs, all on the remote). At 7 to 10
   agents that is ~1.4 MB of new blobs a minute, ~80 MB an hour, until git packs them as deltas. No project on this
   machine has its `.darg` on the branch yet, so this hasn't happened here. **WOR-0343** holds a conversation copy out of Auto-sync's rounds until it has been still 10 minutes (Sync now, closing and the leaving check commit it at once): the same probe now pushes no conversation blob over the three turns and one of about 1.02 MB once it is still (`ConversationSyncTests`).

Already shared or batched, so no action: the leftover-process watcher (`ChildProcesses`, one 300 ms snapshot for all
sessions), streamed text (`StreamInbox`, merged every 40 ms), agent file writes (latest per agent wins), the token
ledger, GitHub visibility (kept 10 min), blockers' lookup (`BlockIndex`, from the pass), plans and reports (stamp
caches). File watchers are per project or per shown board, never per agent. The briefing and system prompt are
constant strings, built per start but trivially.

### Fixes, ranked by saving against effort

| # | fix | saving at 10 agents | effort | card |
|---|---|---|---|---|
| 1 | Batch Work on N and a flow's stage starts: move every card, then one board read; do a start's file work (disk check, artifact folders, MCP args, the spawn) off the UI thread | freezes of 2.4 to 5.5 s to under 0.3 s | M | [WOR-0318](card:WOR-0318) |
| 2 | Cache `McpServers.LaunchArgs` by the stamps of the files it reads; write `mcp/<project>.json` only when it differs | ~10 file reads and a parse of `~/.claude.json` per start to a stat each | S | [WOR-0319](card:WOR-0319) |
| 3 | Don't re-read the agent store on Darg's own saves (know its writes, as `ProjectFile.TakeWritten` does); read only changed records | ~6 whole-store reads (5.6 MB parsed each) per agent turn to none | S | [WOR-0320](card:WOR-0320) |
| 4 | Cache the profile pick per card text, purpose and profiles.md stamp | a claude process (~8 s, ~4,300 tokens, ~0.5 GB at its peak) per rework or QA round of a card; up to 1.66 picks a minute at 11+ | S | [WOR-0321](card:WOR-0321) |
| 5 | Coalesce `CardAgentChanged`'s work into one posted pass per dispatcher turn, `Fill` reuse the timer's disk reading, QA/Improve reload only on their end | the per-event O(cards × agents) walks and 150 ms UI waits inside the turn-end freezes | S | [WOR-0322](card:WOR-0322) |
| 6 | Parse cache for card files (mtime and length) under `ProjectBoards.Read`, and let `Queues.Look`, `StartQueued`, `CardBranchOf`, `CleanWorktrees`, the API and `SyncDecisions` answer from the last pass; `MovedWatch` not cause a second pass | each pass reads only changed cards; 5 extra full reads gone | M | [WOR-0323](card:WOR-0323) |
| 7 | Skip `CardTravel.AfterTurn`'s git when the branch's ref hasn't moved since the last look | 5 git processes (~270 ms) per card agent per turn to a file read when nothing was committed | S | [WOR-0325](card:WOR-0325) |
| 8 | Write `running-agents.json` / `was-running.json` / `usage.json` once per change burst, from one thread, through a temp file | 5 writes per agent per turn to ~1; no torn `usage.json` | S | [WOR-0326](card:WOR-0326) |
| 9 | Copy only what a conversation grew by since the last copy (append the tail), and keep `session/` out of every-turn commits | locally small (~1.4 MB a minute at 7 to 10); on a synced `.darg`, ~80 MB of blobs an hour to the turns' few KB each | S to M | [WOR-0324](card:WOR-0324) |
| — | `agents.log` line batching, `ChildProcesses`' per-group set | a few ms | — | not worth a card |

Order to take them: 1 and 2 together (the start path), then 3 and 5 (the turn-end burst), then 4, 6, 7, 8, and 9
before the first project's `.darg` goes on its branch. Measure again with `per-agent-counts.ps1` and `by-agents.py`;
WOR-0315 (how many agents Darg can run before something breaks) reads the same numbers.

## What the piles in Task Manager are (2026-12-05, WOR-0312)

After WOR-0293 no hook starts bash, yet Task Manager still showed 35 bash, 55 conhost, 18 CefViewWing, 7 grep, 6 tail
and 4 head beside 14 claude. Counted again at 17:05 with 15 claude running, then at 17:25 with 18 claude, using
`pwsh -NoProfile -File tools/perf/process-census.ps1`. The script walks each process's live parents to a cause, and
follows a Git Bash program that has no Windows parent through Git Bash's own process table (`ps -e`, which keeps the
cygwin parent across an exec) back to its bash. Every process was accounted for. All but two were live work:

| process | count (17:05 / 17:25) | parent | cause | leaked? |
|---|---|---|---|---|
| bash.exe | 35 / 62 | claude.exe | **An agent's Bash call that is still running.** Claude Code starts Git's `bin/bash.exe`, a small launcher, which starts `usr/bin/bash.exe`, which forks one more bash per pipeline stage that runs a Windows program (it waits on that program). So `pwsh tools/test.ps1 \| tail -30` is 3 bash for as long as the suite runs. At 17:05, 12 agents had a test run going in the foreground at once, most waiting for one of `test.ps1`'s two slots (WOR-0299). None came from hooks. | no |
| grep.exe, head.exe, tail.exe, sleep.exe | 7, 5, 5, 0 / 6, 2, 2, 12 | none alive | **The later stages of those same pipelines** (`\| grep -E "Passed!\|Failed!" \| head -5`), and the `sleep 5` of `until grep -q …; do sleep 5; done` waits. Git Bash runs a stage by forking a bash that then execs the program, and that forked bash's Windows process exits once the program starts. So the program's parent id names a dead process, which reads as an orphan in Task Manager. Each one traced back to a live Bash call. | all but one pair: a Monitor's `tail -f …/wor-0279/…test.log \| grep --line-buffered …`, started at 02:16, with its worktree deleted. It had run for 15 hours and used 54 s of CPU when it was ended. |
| conhost.exe | 58 / 86 | claude.exe (15 / 18), the usr/bin bash of each Bash call (12 / 25), StreamDock's node plugins (13 + 3), dotnet build nodes and test hosts, cmd of each PowerShell call, services (Sunshine, Jellyfin, Google Drive) | Windows gives every console program started without a console a hidden one of its own. Darg starts claude with no window, so each claude has one; Claude Code starts each shell the same way. About 1.5 MB private each (87 MB for 60). | no |
| CefViewWing.exe | 18 / 18 | StreamDock.exe | **StreamDock's embedded Chromium**, nothing to do with Darg or Claude: 1 GPU process, 3 utility, and 14 renderers, one per HTML page its plugins keep open (12 of its installed plugins are HTML: clocks, calendar, weather, memo, screensaver and others that came with it). Running since StreamDock started (12-04 17:31), 554 MB private in all. Two animated clock renderers had used 156 s and 99 s of CPU in a day. | no |

**The leak, and why parent-following missed it.** Claude Code ends a Bash call, and its session's exit ends what
remains, by killing the shell's process tree, and a tree follows parent ids. Darg's own `ChildProcesses.Leftovers`
also follows parent ids (every 300 ms). An exec'd pipeline stage has no live parent, so neither one reaches it. A stage
that ends by itself (grep reaching the end of its input, head, `sleep 5`) does no harm. One that never ends, such as
`tail -f`, a Monitor's usual shape, lives on until something kills it. Darg's kill-on-close job didn't end it at
Darg's 15:21 restart either: the msys2 runtime asks to break away from its job whenever that job allows it (a
workaround for Windows' compatibility assistant, in `winsup/cygwin/spawn.cc`), and Darg's job allows it for the
updater. So every bash an agent starts, and everything that bash runs, leaves Darg's job. A real `claude -p` run
reproduced the leak: claude exited and its `tail -f` kept running.

### Fixed in Darg (`ChildProcesses.Leftovers`, `AgentSession.IsLeftBehind`)

- Each agent session's claude.exe now also goes in a job of its own that only records who belongs. It has no limits,
  is never ended as a whole, and doesn't allow breaking away. Windows keeps a process in its creator's job whatever
  happens to the creator, so an orphaned stage is still a member. As the innermost job, this is the one Cygwin asks
  about, so Git Bash stops breaking away: it stays in the session's job and in Darg's kill-on-close job too.
- When the session ends, members whose name `LeftBehind` picks are ended. That now includes Git Bash's pipeline
  programs (tail, sleep, cat, tee, grep, head, sed, awk, sort, uniq, wc, cut, tr, less, yes): once the session has
  ended, none of them is anyone's daemon. bash and sh are left out, because a daemon may have been started under one.
  Daemons (claude-draw, Forge) still outlive the session.
- Checked: `ChildProcessesTests.A_pipeline_stage_Git_Bash_ran_outlives_a_tree_kill_and_ends_with_its_session` runs a
  `tail -f` stage, kills the shell's tree as Claude Code does (tail survives), then ends the session's group (tail
  goes). It fails with the job taken out, and fails if breaking away is allowed. A real `claude -p` running its Bash
  tool inside a job that refuses breakaway worked, and its bash, sleep and tail were members.

### Not changed, and why

- Three bash and a conhost per running Bash call are Git Bash's and Claude Code's design. They last only as long as
  the call, and cost about 5 MB of private memory each. Pointing Claude Code at `usr/bin/bash.exe` directly
  (`CLAUDE_CODE_GIT_BASH_PATH`) would save one bash per call, but it skips the launcher's PATH and MSYSTEM setup, which
  is too risky for 5 MB.
- A conhost per claude: starting claude detached from any console instead would give every console program it starts
  (each hook's PowerShell, git, bash) a conhost of its own, which is more of them, not fewer.
- CefViewWing is StreamDock's. Removing the HTML plugins that aren't on any key, in StreamDock's own plugin
  manager, would remove a renderer each (about 15 to 50 MB). That is the person's setup, not Darg's.
- An expired Monitor (30 minutes at most) or a stopped one, while its agent runs on. Claude Code kills the Monitor's
  bash, and its `tail -F | grep` stages stay. A count at 18:35 found 3 such pairs, 45 to 85 minutes old, under agents
  that were still running. The session-end fix above reaches them only when the agent's session ends. Fixed by
  WOR-0330, below.
- The PowerShell tool's pipelines run in Microsoft Store pwsh, whose children go into its package's job. Those are
  still covered only by parent-following (WOR-0170), as before.

## An expired Monitor's tail -f, while its agent runs on (2026-12-06, WOR-0330)

Every `ChildProcesses.StrayEvery` (3 minutes) each live session's group (`Leftovers`) looks through its membership job.
A member is a stray, and is ended, when `LeftBehind` picks its name, its Windows parent is gone (true of every pipeline
stage, live or not, so this alone says nothing), and Git Bash's own table (`ps -e`, run from beside the program's exe,
the same reading `process-census.ps1` does) gives it a cygwin parent that has gone: not listed, or listed with a
WINPID that isn't running, since Cygwin's table can keep an entry for a killed process. A stage whose bash still runs
is that bash's; a Git program started straight from a Windows process (PowerShell running `grep.exe`) keeps a live
Windows parent and is never looked at. ps runs only when some group has a member that passes the first two tests, once
per Git install, off the timer thread, one look at a time.

Measured first: after `taskkill /T` on a Monitor-shaped `bash -c "tail -f log | grep x"`, `ps -e` still listed tail and
grep with the dead bash's cygwin PID as PPID, and that PID was no longer listed.

Checked: `ChildProcessesTests.An_expired_Monitors_tail_ends_while_its_session_runs_and_a_live_one_stays` runs two
sessions (Windows PowerShell standing for claude.exe, each running a Monitor's pipeline through Git Bash, looking every
second), kills one bash's tree as Claude Code does, and sees that tail end within the look while its session runs on,
and the other session's tail still running after several looks. It fails with the `End` call taken out.
`Orphans_are_stages_whose_cygwin_parent_ps_no_longer_lists` pins the reading of `ps -e`.

What it doesn't reach: Darg's own agents on Windows have no Bash tool since WOR-0313, so they start no Monitor; this
covers a session that still has one (an older installed copy, or Bash turned back on) and a bash an agent starts from
PowerShell only when that bash is in the session's job, which the Store pwsh's children aren't (WOR-0170). It is
Windows only: on Mac and Linux a pipeline stage keeps a live parent while its shell runs.

Checked in use (2026-12-12, WOR-0350): the installed copy (in its install folder) holds 945a59c, which has 62d0e3c. The census,
run with 27 sessions under Darg, listed no tail or grep at all (`Get-CimInstance` for `tail.exe` / `grep.exe` agreed), so
none was leaked; its one leak was a 12-minute-old conhost whose bash had gone, not a pipeline stage. This is a clean
reading but not the day of Monitors the card asked for: every Darg agent on Windows has no Bash tool (WOR-0313), so no
Monitor ran, and the sweep had nothing to find. The real-use case only arises with Bash turned back on; the test above
is what pins the sweep.

Again on 2026-12-13 (WOR-0350, a day on): the installed copy (in its install folder, product version +945a59c, built 12 December)
holds 62d0e3c; the census with 27 sessions under Darg listed no tail, grep or bash, and `Get-Process tail,grep,bash`
found none. Its one leak was a conhost whose bash had gone, not a pipeline stage. No leaked tail or grep under sessions
Darg started, but still because no Monitor ran (no Bash tool, WOR-0313), so this closes the check without proving the
sweep in real use; only the test above does that.

## No bash, grep, head or tail: PowerShell in place of Bash (2026-12-05, WOR-0313)

What made them, from a machine-wide snapshot with 17 agents open (the causes WOR-0312 names): every live Bash call
is three bash processes (Git's `bin\bash.exe` launcher, `usr\bin\bash.exe`, and a forked bash per pipeline stage) and
a conhost, plus one program per pipeline stage. Agents pipe their test runs through `grep` and `head`
(`tools/test.ps1 ... | grep -E "Passed!|Failed!" | head -30`) and watch logs with the Monitor tool's
`tail -f log | grep`. Git Bash runs a stage by forking a bash that execs the program and exits, so grep, head and
tail name a parent that is gone, so Claude Code's tree kill misses them (WOR-0312, above, now ends them when the
session ends; this section stops them being started). The
snapshot held 46 bash, 9 grep, 6 head, 2 tail and 68 conhost: 17 conhosts were the claude processes' own, 18 the
live bash calls', 13 another program's.

So on Windows Darg now starts every agent with `--disallowedTools Bash` and `CLAUDE_CODE_USE_POWERSHELL_TOOL=1`
(`AgentShell` in Core, applied in `AgentSession.Start`, so card agents, chats, flow stages, planners and Fettle
alike; denying Bash also turns the PowerShell tool off unless that variable says on). Every agent's briefing says
to search with Grep, find files with Glob, read with Read, and filter inside PowerShell (`Select-String`,
`Select-Object -First`) rather than piping into another program. A PowerShell call is Claude Code's cmd launcher
(`cmd /d /s /c "chcp 65001 & pwsh -NoProfile ..."`, holding the call's one conhost) and one pwsh, already
`-NoProfile`, so no shell setup runs again per command and filtering stays in that process. Nothing watches for or
ends leftovers: the programs are never started, which also leaves an expired Monitor's `tail -F | grep` nothing to
leave behind on Windows (WOR-0330's sweep, above, is for sessions that still have Bash). What is lost: the Monitor tool, which Claude Code builds on Bash
and which goes with it (a long job runs with `run_in_background` and its output file is read when it ends), and
bash itself, which an agent can still start from PowerShell for a script that needs it. Mac and Linux keep Bash.
The person's commit-footer gate (`check-ai-attribution.ps1`) now matches the PowerShell tool too, or commits made
through it would pass unchecked (they already could, since the PowerShell tool was on beside Bash).

Measured with `pwsh -NoProfile -File tools/perf/agent-cost.ps1 -Variants bash,darg -Counts 1,10 -Turns`, Haiku, the
person's hooks on, no MCP server. **bash** is what Darg started before (Bash on), **darg** what it starts now. Three
turns per agent, sent to all at once: plain ("reply ok"), Read, and a shell turn asking for `git log` filtered to its
first three lines that mention WOR in the same command (the bash variant names the Bash tool, as real agents mostly
use it: 2352 of 3516 calls). The script now counts each session's processes through a job of its own as well as by
parent ids, since a pipeline stage's parent is gone (the first runs counted no grep or head for the same pipeline),
and drops a child that started before its supposed parent (a hook shell's reused id had pulled other agents' dotnet
and Darg into a 10-agent count).

One agent, processes each turn started (18:10 run):

| variant | turn | processes started | shell tools used | still running after the turn | children's CPU |
|---|---|---|---|---|---|
| bash | plain | 2 powershell, 2 conhost, 1 git | | none | 1.02 s |
| bash | Read  | 3 powershell, 4 conhost | 2 Read | none | 1.80 s |
| bash | shell | **6 to 7 bash, 1 grep, 1 head**, 5 to 7 conhost, 3 powershell, 3 git | 2 Bash | none | 1.19 to 2.14 s |
| darg | plain | 2 powershell, 2 to 6 conhost, 1 to 3 git | | none | 1.36 to 1.94 s |
| darg | Read  | 3 powershell, 3 to 5 conhost | 2 Read | none | 1.67 to 2.39 s |
| darg | shell | **no bash, grep, head or tail**: 1 cmd, 1 chcp, 2 pwsh, 5 conhost, 3 powershell | 2 PowerShell | none | 2.55 to 4.47 s |

The grep and head of the bash row come from a 17:56 run of the same turn; the 18:10 run's pipeline was over before
a look caught it. Ten agents at once (17:43 run, the tree count with the start check; the 18:10 run at 10 missed
most short-lived processes on a machine busy with other agents' test suites, turns taking 50 to 126 s, so it is
left out):

| variant | at rest, all ten | shell turn, per agent | shell tools used | still running after |
|---|---|---|---|---|
| bash | 10 claude, 10 conhost | **4.7 bash**, 6.2 conhost, 4 powershell (hooks), 0.4 git | 20 Bash, 20 Grep | 1 conhost, 2 git |
| darg | 10 claude, 10 conhost | **no bash, grep, head or tail**: 1 cmd, 1.9 pwsh, 5.8 conhost, 3.9 powershell (hooks) | 20 PowerShell, 20 Grep | none |

So with ten agents open there is one conhost per agent at rest (the claude process's own console, which Darg
creates by starting it windowless), and no bash, grep, head or tail at any point. During a turn each child Claude
Code starts (a hook's powershell, a git call, a PowerShell command's cmd) has a conhost of its own for as long as it
runs, because Claude Code starts them hidden, which gives each a new console; Darg can't change that from outside.
Sharing one console between all of Darg's claude processes would save the per-agent one (about 2 MB private and
8.5 MB working set each): [WOR-0327](card:WOR-0327).

## One console for every claude (2026-12-06, WOR-0327)

Darg now has one hidden console of its own (`SharedConsole` in Core, made off the UI thread as Darg starts): it starts
a windowless `cmd /d /q /k` waiting on its stdin, `AttachConsole`s to that cmd's console, then lets the cmd go; the
console lives while anything is attached. From then on `AgentSession.Start` and Haiku's one-shots start claude without
CreateNoWindow (`SharedConsole.Use`), so it inherits that console instead of getting one. The console is made the way
CreateNoWindow makes one, so it has no window and Windows Terminal, as default terminal, never takes it (it takes only
windowed consoles). Agents started before it is made, or any start when making it failed (said in exits.log as
`no shared console: …`), keep CreateNoWindow, since a console program started by a process with no console would get a
console with a window. A process that already has a console (the test host, a console build) is left alone for the
same reason, and so nothing shares a console a person can see or press Ctrl+C in.

Ctrl events: Darg registers a handler that swallows every one (a GUI program with no console never gets them), so a
Ctrl+C or Ctrl+Break on the console never closes Darg (checked by sending both to the console of a debug copy with 11
fake agents: Darg carried on). The cost is that the agents now share one console, so an event sent to it (group 0)
reaches every claude rather than one: the Ctrl+Break of that check ended all 11 fake agents. claude.exe imports
`GenerateConsoleCtrlEvent`, but every agent is the same program and takes an event the same way, so an event a claude
sends to its own console and survives, the others survive too. What it starts with windowsHide (hook shells, git, a
PowerShell command's cmd) has a console of its own as before, which Darg can't change.

`pwsh -NoProfile -File tools/perf/agent-cost.ps1 -Variants darg -Counts 10` (09:24 run; the darg variant now starts
claude on the script's own console, as Darg starts it on its hidden one, and the row's Consoles counts the conhosts
the sessions hold at rest plus that one):

| variant | at rest, all ten | processes per agent | Consoles |
|---|---|---|---|
| darg before | 10 claude, 10 conhost | 2 | 10 |
| darg now | 10 claude | 1 | 1 |

In the app (a debug copy, 11 fake agents and Fettle's spare): no conhost under any of them, one conhost in all
(the holder's, its cmd gone), no Windows Terminal process started. `SharedConsoleTests` runs the real thing in a
process with no console (the test assembly's own `Main`, run by a dotnet started with DETACHED_PROCESS): three children
started through `Use` make no conhost, where without it they make three.

What it costs: a PowerShell command is dearer to start than a bash one. The Microsoft Store pwsh 7 takes 0.5 to
1 s of CPU a call here (14.9 s for 20 calls at ten agents), against 0.36 to 0.48 s for the three bash processes of a
Bash call. Fewer processes, slightly more CPU per command; memory per agent and start-up are unchanged (450 to 460 MB
private, 3.0 to 3.3 s of start CPU at ten).

## How many at once: 1 to 40 agents, and what breaks first (2026-12-05, WOR-0315)

WOR-0314 above measured what Darg redoes per agent at 1, 5 and 10. This takes the count to 20 and 40, asks what fails
first, and sets a ceiling. Two halves, because no machine here can hold 40 real sessions:

- **Darg's side, with fake agents:** `pwsh -NoProfile -File tools/perf/scale.ps1 -Counts 0,1,5,10,20,40 -Touch` (new)
  starts the debug build on a throwaway instance holding a copy of this project's boards (all their cards, so board
  reads cost what they do) plus N open cards, starts an agent on each through the API's `work-on` (as ▶ Work on N
  does, so on the Full sweep flow: each Engineer turn ends and a QA stage starts), and samples Darg every second until
  the turns end: its private bytes, handles, threads and CPU, every process under it, the agents' states through the
  API (which answers on the UI thread, so its answer time is itself a probe), then the run's `stalls.log` and
  `perf.log`. The memory hold is off in that instance so other agents' builds don't hold ours. Fake agents stream 1 tool
  call a second for 60 s and rewrite their cards (`-Touch`). Raw files: `.shots/scale/` (per count `stalls-<n>.log`,
  `perf-<n>.log`, `agents-<n>.log`, and the run's JSON).
- **Claude Code's side, with real sessions:** `agent-cost.ps1 -Variants nomcp -Counts 1,5,10,20,40` (nomcp is today's
  agent since WOR-0290: no stdio MCP shim, the one-PowerShell-per-event hooks of WOR-0293). It now refuses a count
  that would take commit past `-MaxCommitPct` (80) at `-PerAgentMB` (520) a session; with 15 other Claude sessions
  running, 20 and 40 were refused (92% and 115% of the 44.4 GB limit). Their rows are worked out from the measured
  per-session cost, which stayed flat from 1 to 12 here and in WOR-0292.

The machine was busy throughout (15 to 18 other Claude sessions, their builds and suites), so times swing between
runs; counts, memory per process and thread counts don't.

### The table

Darg with N fake agents (one run per count):

| agents | Darg private, peak | Darg handles / threads, peak | pool threads / queued, peak (perf.log) | Darg CPU | processes under Darg, peak | UI held in all / worst stall | agents API answer, worst | `work-on` took |
|---|---|---|---|---|---|---|---|---|
| 0 | 303 MB | 1,325 / 104 | 6 / 1 | 0.28 cores | 3 (Fettle's spare) | 0 | 0.13 s | |
| 1 | 562 MB | 1,378 / 107 | 12 / 1 | 0.29 | 9 | 0.7 s / 0.5 s | 0.19 s | 0.45 s |
| 5 | 597 MB | 1,558 / 123 | 34 / 13 | 0.29 | 36 | 6.5 s / 2.9 s | 22.6 s | 2.7 s |
| 10 | 640 MB | 1,715 / 143 | 53 / 39 | 0.29 | 65 | 11.0 s / 4.4 s | 30 s (timed out) | 3.8 s |
| 20 | 651 MB | 1,993 / 169 | 79 / 87 | 0.23 | 117 | 27.4 s / 8.9 s | 30 s (timed out, most calls) | 30.4 s |
| 40 | 651 MB | 2,092 / 177 | 102 / 160 | 0.26 | 141 | 30.0 s / 8.0 s, plus a 15.3 s Work on stall perf.log saw that stalls.log didn't | 30 s (timed out, all but one call) | 34.7 s |

After WOR-0331 (every child's pipes read on threads of their own, `Pipes` in Core), the same run at 20 and 40
(2026-12-06, the machine as busy):

| agents | Darg private, peak | Darg handles / threads, peak | pool threads / queued, peak (perf.log) | UI held in all / worst stall | agents API answer, median / worst | `work-on` took |
|---|---|---|---|---|---|---|
| 20 | 677 MB | 2,436 / 232 | 16 / 0 | 7.3 s / 5.0 s | 4 ms / 351 ms | 4.9 s |
| 40 | 724 MB | 3,368 / 355 | 19 / 0 | 15.2 s / 9.0 s | 19 ms / 417 ms | 8.5 s |

Nothing queues on the pool any more and the API answers in under half a second at 40; perf.log's 5 s lines come on
time. Darg's threads grow by 3 a session (stdout, stderr, stdin), ~256 KB of stack reserved each. The stalls left are
Work on's own (`Work on picked`, WOR-0318) and turn ends (`TurnFinished`, WOR-0322).

The 0 row's 3 processes are Fettle's spare session (WOR-0235). Processes per fake agent are cmd, python and conhost
plus a Haiku pick's; a real agent is claude.exe and conhost while idle (claude.exe alone since WOR-0327), plus 2 PowerShell and 2 conhost per turn for
the hooks (WOR-0293). Darg CPU is a quarter of a core with no agents at all (found in WOR-0333, below), and doesn't move with the count.

**Darg idle (WOR-0333).** The quarter of a core with no agents was two things that ran whether anything changed or not:
Fettle's bob and blink, animations with `IterationCount="Infinite"`, which keep Avalonia drawing every frame (about
0.13 of a core), and `ChildProcesses`' shared look at every process on the machine every 300 ms, to follow what a
session starts (about 12 ms of CPU a look with 450 processes running, so 0.04 of a core), which Fettle's spare session
alone keeps going. Fettle now sits still and blinks once every 4.3 s (`Views.Beat` adds a class for 0.3 s, so a one-off
animation plays and nothing draws between), and an endless animation applies only to a `.working` state
(`IdleAnimationTests`). The look is skipped while nothing a session has seen could have started a process
(`ProcessGroup.Quiet`): the session's membership job has had no new process, no member's handle count moved (an idle
claude.exe's stays put, though its CPU cycles change on nearly every look) and no process outside the job ran a cycle.
`WorkTimer` also passes over old timings files by the listing's write time rather than a stat each (4,000 files every
20 s), stat'ing only the recent ones. `pwsh -NoProfile -File tools/perf/idle.ps1` measures it (window shown, no agents, no API calls, one minute; exit
1 at 0.05 cores or more; `-RealClaude` makes Fettle's spare a real claude): 0.18 to 0.20 cores before, 0.062 with the
animations gone, 0.015 with the look skipped too, 0.014 with a real claude as the spare.

Real sessions (`nomcp`), per session; 20 and 40 from the per-session figures:

| sessions | private (commit) each | working set each | processes each, idle | start CPU each | idle CPU, all | commit added | ready (mean, all started together) |
|---|---|---|---|---|---|---|---|
| 1 | 530 MB | 259 MB | 2 | 3.4 s | 3% of a core | 0.4 GB | 1.4 s |
| 5 | 464 MB | 229 MB | 2 | 2.5 s | 3% | 2.4 GB | 8.2 s |
| 10 | 443 MB | 224 MB | 2 | 2.8 s | 9% | 4.8 GB | 9.7 s |
| 20 | ~450 MB | ~225 MB | 2 | ~2.8 s | ~20% | ~9.5 GB | not run (refused: 92% of commit) |
| 40 | ~450 MB | ~225 MB | 2 | ~2.8 s | ~40% | ~19 GB | not run (refused: 115% of commit) |

Each working session adds, per turn, the hooks' ~1.2 to 1.7 s of PowerShell CPU and a burst to ~415 MB of tree working
set at the turn's end (WOR-0293), and whatever it builds and tests: a suite peaks near 2 GB and a cold build near
1.8 GB ([agent-build-cost.md](agent-build-cost.md)).

`git worktree add`, which every card agent runs as it starts, on one repo at once (`scale.ps1 -GitWorktrees n`, a
shared clone of this repo): 1 alone 3.3 to 7.6 s on the busy disk, 10 at once 14 s, 40 at once 45 s, none failed. Git
takes a lock per worktree, so it queues on the disk, not on a lock, and grows linearly.

### What breaks first: the thread pool, from about 8 agents

**Each agent holds a thread-pool thread per pipe for its whole life.** `AgentSession` reads claude's stdout and
stderr with `await ReadLineAsync()`. On Windows a redirected process pipe is opened for synchronous I/O, so each
"async" read is a blocking read on a pool thread. Checked on its own with `dotnet run tools/perf/poolcheck.cs -- n`
(new): with n children whose pipes are read that way, a trivial pool work item waits 0 ms at 5 children, **5.1 s at
10, 21.7 s at 20 and 25.2 s at 40** (until the children exit and free their threads); with each pipe read on a thread
of its own (`-- 40 threads`), 15 ms. The pool's minimum is the core count, 16 here, so 8 agents' pipes fill it, and
past that it adds threads slowly while everything else queues. Haiku picks and git and gh calls read their output the
same way, so a burst of starts (N sessions plus N Haiku picks plus a spare) gets there sooner: 5 cards started
together already queued 13 items and held one agents call 22.6 s.

Everything Darg does off the UI thread is on that pool: board passes (WOR-0227), agent saves, the API's handlers,
the stdin writes, `UiIo.Within`'s disk work, the perf timer. So past ~8 agents:

- the API stops answering (30 s timeouts at 10, 20 and 40), so the phone and Fettle stop working;
- `work-on` takes 30 s at 20, because starting work awaits a fresh board pass (WOR-0305) that waits in the queue;
- **every `UiIo.Within` becomes a full 150 ms UI wait**, because its work can't get a thread: `Fill` runs one
  (`CheckDisk`) on every agent state change, so each start and turn end holds the UI 150 ms or more. That is most of
  the per-start cost WOR-0314 measured and much of the 27 to 30 s of UI held at 20 and 40;
- an agent's output isn't read while its reader waits for a thread, so it blocks on a full pipe and slows down
  (at 20 and 40 the turns hadn't all ended 150 s after a 60 s fake turn);
- perf.log's 5 s lines came 25 to 39 s apart at 20 and 40, so the instruments go blind as well.

Real use shows it as well: since 2026-12-04 the real instance's perf.log has 314 lines with the pool over 20 threads (up to 79),
50 of them with work queued (up to 54 items), and one minute where 3 agent starts held the UI 10 s with 16 items
queued.

### What grows faster than the count

- **The pool queue:** 1, 13, 39, 87, 160 items at 1, 5, 10, 20 and 40, so waits grow with it: the queue's length
  times what each item waits.
- **Starting N cards:** N moves and N + 1 whole-board reloads on the UI thread (WOR-0314's item 1, WOR-0318), so
  N times the board's size. With 395 cards, ~330 ms a card, 15.3 s at 40.
- **Each state change walks every agent and every card** (`Agents.Any`, `CountRunning`, `MarkNeeds`, the Blocked
  scan; WOR-0322): N agents changing state in a burst is N × (N + cards) of work.
- **`running-agents.json` rewritten whole on every state change** (WOR-0326): N writes of an N-entry file in a burst.
  Fixed: it, `was-running.json` and `usage.json` are now written by one `BurstWriter` each, once per 250 ms burst,
  through a temp file, and a file whose text didn't change isn't written (ten agents flipping together: one write).

Linear and not a problem: Darg's own memory (+3 to 6 MB a fake agent; it peaked at ~650 MB from 10 agents on),
handles (~20 an agent), threads (~3 an agent, mostly the pool's), git worktree adds.

**Memory is linear, and the real ceiling after the pool.** ~450 to 530 MB of commit a session, flat with the count.
On this PC (44.4 GB commit limit) the memory hold (WOR-0294, 85%) stops new agents at 37.7 GB. Without Claude's sessions
the machine sat near 21 GB (28.4 GB measured with 15 sessions holding 7.4 GB), which leaves room for about 30 idle sessions, or about 15 to 18 working ones
once two test suites and two builds (the slots allow two suites; builds bypass them) and a burst of Haiku picks are
counted in. Past that the hold makes new agents wait, which is the right failure.

### The ceiling

- **Today: 8 agents at work at once across the instance.** Past that Darg's own pool is full, the API and phone stop
  answering, and every start and turn end freezes the UI. Fettle's spare and the Haiku picks count towards it.
- **With WOR-0331 (pipes on threads of their own), WOR-0318 and WOR-0322: about 15.** Memory then sets it, and the
  memory hold already turns the next ones into a wait rather than a crash.
- **Design to 20 working, 40 alive** (most idle or resting, which idle close keeps cheap) on a 32 GB machine; past
  that, only fewer live claude processes help (see the options above).

### Changes to raise it, ranked

| # | change | what it moves | effort | card |
|---|---|---|---|---|
| 1 | Read each session's stdout and stderr (and write its stdin) on threads of its own; the same for Haiku picks, git and gh output | the ceiling from ~8 to memory's ~15; API answers again at any count; `UiIo.Within` back to its real disk time | S | [WOR-0331](card:WOR-0331) |
| 2 | A cap across the instance, not only per project (default 15; 8 until #1 lands) | turns everything past the ceiling into a visible wait, whatever the projects' own caps | S | [WOR-0332](card:WOR-0332) |
| 3 | Batch Work on N and flow stage starts, file work off the UI thread | the O(N × cards) start freeze (15 s at 40) | M | [WOR-0318](card:WOR-0318) |
| 4 | Coalesce a state change's work; `Fill` reuses the disk timer's reading | the O(N²) burst at turn ends; no UI wait on the pool | S | [WOR-0322](card:WOR-0322) |
| 5 | Cache the Haiku profile pick | up to N extra claude processes in a burst of N starts | S | [WOR-0321](card:WOR-0321) |
| 6 | Write running-agents and usage files once per burst | O(N²) writes in a burst | S | [WOR-0326](card:WOR-0326) |
| 7 | Find Darg's 0.2 to 0.28 cores with nothing running | not a scaling cost; it is there at 0 agents | done: 0.015 cores (above) | [WOR-0333](card:WOR-0333) |

Then measure again with `scale.ps1 -Counts 1,5,10,20,40 -Touch`: after #1 the pool queue column should stay near 0
and the API under a second at 40.
