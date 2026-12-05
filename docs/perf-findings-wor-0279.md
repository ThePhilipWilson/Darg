# Slowdowns on the real instance (WOR-0279)

Measured 2026-12-05 from the installed copy's own logs (`%APPDATA%\Darg\home`): `stalls.log` and `perf.log`, 2026-12-04 14:00 to 2026-12-05 02:00 (12 hours of use, 333 stalls, 56 with a UI-thread stack), and `agents.log` (125 sessions, 98 finished turns, 2026-12-04). That is one day, not a week.

## UI stalls: the UI thread waits on the disk

The UI thread was held 1258 s in total, 173 stalls over 1 s, worst 82 s. 342 s sat in named sections and 916 s in no section. Of the 56 stalls with a stack, the first Darg frame and the leaf frame say the same thing: **a single synchronous file-system call on the UI thread, on a drive that was busy with something else** (the bad hours, 14:00 to 17:00, are when several agents built and ran test suites).

| Where the UI thread was | Stalls | Held (s) | Fix |
|---|---|---|---|
| `DiskSpace.Read` (free space, from `AgentsViewModel.CheckDisk`, run by every `Fill` and every `Start`) | 24 | 94.9 | read off the thread, wait at most 150 ms, keep the last reading |
| `ArtifactStore.AgentFolder` (a `CreateDirectory` in `Agents.Start`; also the mistake log and reports folder) | 7 | 85.6 | made off the thread, same wait |
| `BoardStore.List` in `Board.BlockersFresh` (stats every board before Work on) | 1 | 76.0 | not changed: WOR-0300 |
| `ShownBoards.Save` (a three-line file, on a board tab click) | 3 | 28.8 | `SaveLater`: kept in memory, written in the background |
| `AgentStore.DeleteFolder` (forgetting an agent) | 4 | 19.3 | deleted off the thread, same wait |
| `CardDecision.Answer`, `AgentStore.List`, `BoardStore.Create`, `ToolItem.Show`, `ProjectFile.Read`, `CardLinks.Prefixes`, `BoardStore.WriteJson`, `PlanDoc.Load` | 1 to 2 each | 3 to 17 each | not changed |

By named section (`analyze.ps1`): `Agents.Start` 118.7 s over 16 stalls (worst 46 s, with its own children under 100 ms: all of it was the calls above), `Agent event TurnFinished` 65 s (mostly a flow stage's next agent starting inside it), `Board.Reload` 31.7 s, `Board.BlockersFresh` 29.6 s, `Agent.Save` 25.8 s, `Agent event ToolResult` 17 s.

Seven stalls of 17 to 82 s (65 s in `Agent event BackgroundTasks` with 2 ms of sections) had no stack and no section. The guess here was that the whole process waited; WOR-0301 (below) found it didn't.

## Agent turns

From `agents.ps1`, over 98 finished turns. Darg's part of a turn is small. Added up: model pick 564 s (median 3.1 s for a flow stage, 8.0 s for QA; worst 71 s), Claude Code start-up 707 s (SessionStart hooks 94 s), the transcript wait 15 s, spawn 3.5 s. Claude's own part was 16 000 s of model time and 136 000 s of tools and the rest, which is the work itself. So the turns that felt slow were slow because of what the agent ran, plus the pick and start-up in front of them:

1. Model pick, 564 s in all: the Haiku pick is a whole `claude -p`. A flow stage's pick is asked every time with the same job text shape.
2. Start-up 707 s: the chat that took 80.6 s to start (with hooks 80 s) and the two flow stages at 43 to 48 s were all in 15:57 and 10:56, when the drive was busy too.

## Not fixed: a card each, with the evidence above

- `Board.BlockersFresh` stats every board.json before Work on or a move (76 s once, 29.6 s in all): WOR-0300.
- Seven whole-process stalls of 17 to 82 s with no section and no stack (about 340 s): WOR-0301.
- Model pick for flow stages (about 3 s each, 140 s over the 46 first turns here): WOR-0302.
- The remaining one-call stalls in the table (`CardDecision.Answer` 17 s, `AgentStore.List` 12 s) are the same class; `UiIo` is the tool for them, and the next stall log will say which still matter.

## Before and after

Before: the numbers above. After: needs the installed copy rebuilt from this work and a day or so of use, then `pwsh -File tools/perf/analyze.ps1` and `tools/perf/agents.ps1` and a comparison of the `DiskSpace.Read`, `AgentFolder`, `ShownBoards.Save` and `DeleteFolder` stack rows and the `Agents.Start` section (118.7 s over 16 stalls before). An agent can't publish (closing the installed copy kills its own host), so this step is the person's; the card is marked blocked until the installed copy holds the fix commit.

## The stalls with no stack (WOR-0301)

Read 2026-12-05 from the same logs.

- **Only the UI thread was held, not the process.** perf.log's line comes from a thread-pool timer, and it ticked on time all through the two longest: at 14:09:33, 14:10:33 and 14:11:33, inside the 63 s stall that ended at 14:09:30 and the 82 s one from 14:10:30 to 14:11:52. CPU those minutes was 0.05 to 0.07 cores, so the UI thread was waiting on something, not computing.
- **The watchdog lost the stacks without saying so.** Of the 139 stalls of 1.5 s or more from 2026-12-04 14:00, 84 (758 s) have no stack; since 17 Nov, 92 of the 174 stalls of 3 to 10 s have none, though the watchdog gets at least one look at each. `StallWatch.Watch` threw away a snapshot that came back after its stall had ended, and logged nothing to say so. Measured here: the first ClrMD snapshot in a process took about 200 ms with D: quiet and **5.5 s with D: at queue 4 to 17** (other agents' builds); the integration test's took 0.9 s with D: 100% busy; once warm, a snapshot took 40 to 110 ms, even under six fsync writers on D:. So a stall of a few seconds could end before its snapshot came back, and on a busy afternoon most did.
- **What held the UI thread in those stalls is not named yet.** Each of the 55 that did get a stack was held by a single synchronous file-system call (the table above). These are probably the same kind, but nothing in the old logs shows it.

Fixed, so the next log names each one: a stall of 1.5 s or more now carries the machine's load at the watchdog's first look (commit, free RAM, page reads per second, each disk's queue and how busy it was: `MachineLoad`), and without a stack a `no stack:` line saying why (the snapshot hadn't come back, the watchdog was still busy with an earlier stall's, the watchdog's own thread didn't run so the whole process was held, or stacks are off). A snapshot that comes back late follows its stall as a `late stack`. The machine is read on a thread of its own beside the snapshot, never in front of it: a cold read took 650 to 700 ms, and QA found that delayed the stack and gave a false reason when a stall ended during it. ClrMD and the PDH counters are warmed up 20 s after start, off the UI thread, so the first real snapshot and reading aren't the cold ones. stalls.log is written off the UI thread: an append there on a busy drive would have shown up as the next stall, in no section. `pwsh -File tools/perf/analyze.ps1` adds the count of stalls with a stack, a late stack or none, the reasons for none, where the stacked ones were held, and the longest with the machine's load.

Left: the installed copy rebuilt with this work, a day of use, then `analyze.ps1 -Since <rebuild>` to name what held each long stall. That step is the person's, since an agent can't publish.
