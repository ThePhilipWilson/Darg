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
