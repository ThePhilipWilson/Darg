# Slowdowns on the real instance (WOR-0279)

Measured 2026-12-05 from the installed copy's own logs (`%APPDATA%\Darg\home`): `stalls.log` and `perf.log`, 2026-12-04 14:00 to 2026-12-05 02:00 (12 hours of use, 333 stalls, 56 with a UI-thread stack), and `agents.log` (125 sessions, 98 finished turns, 2026-12-04). That is one day, not a week.

## UI stalls: the UI thread waits on the disk

The UI thread was held 1258 s in total, 173 stalls over 1 s, worst 82 s. 342 s sat in named sections and 916 s in no section. Of the 56 stalls with a stack, the first Darg frame and the leaf frame say the same thing: **a single synchronous file-system call on the UI thread, on a drive that was busy with something else** (the bad hours, 14:00 to 17:00, are when several agents built and ran test suites).

| Where the UI thread was | Stalls | Held (s) | Fix |
|---|---|---|---|
| `DiskSpace.Read` (free space, from `AgentsViewModel.CheckDisk`, run by every `Fill` and every `Start`) | 24 | 94.9 | read off the thread, wait at most 150 ms, keep the last reading |
| `ArtifactStore.AgentFolder` (a `CreateDirectory` in `Agents.Start`; also the mistake log and reports folder) | 7 | 85.6 | made off the thread, same wait |
| `BoardStore.List` in `Board.BlockersFresh` (stats every board before Work on) | 1 | 76.0 | not changed: see below |
| `ShownBoards.Save` (a three-line file, on a board tab click) | 3 | 28.8 | `SaveLater`: kept in memory, written in the background |
| `AgentStore.DeleteFolder` (forgetting an agent) | 4 | 19.3 | deleted off the thread, same wait |
| `CardDecision.Answer`, `AgentStore.List`, `BoardStore.Create`, `ToolItem.Show`, `ProjectFile.Read`, `CardLinks.Prefixes`, `BoardStore.WriteJson`, `PlanDoc.Load` | 1 to 2 each | 3 to 17 each | not changed |

By named section (`analyze.ps1`): `Agents.Start` 118.7 s over 16 stalls (worst 46 s, with its own children under 100 ms: all of it was the calls above), `Agent event TurnFinished` 65 s (mostly a flow stage's next agent starting inside it), `Board.Reload` 31.7 s, `Board.BlockersFresh` 29.6 s, `Agent.Save` 25.8 s, `Agent event ToolResult` 17 s.

Seven stalls of 17 to 82 s (65 s in `Agent event BackgroundTasks` with 2 ms of sections) had no stack and no section: the whole process waited, most likely the same drive.

## Agent turns

From `agents.ps1`, over 98 finished turns. Darg's part of a turn is small. Added up: model pick 564 s (median 3.1 s for a flow stage, 8.0 s for QA; worst 71 s), Claude Code start-up 707 s (SessionStart hooks 94 s), the transcript wait 15 s, spawn 3.5 s. Claude's own part was 16 000 s of model time and 136 000 s of tools and the rest, which is the work itself. So the turns that felt slow were slow because of what the agent ran, plus the pick and start-up in front of them:

1. Model pick, 564 s in all: the Haiku pick is a whole `claude -p`. A flow stage's pick is asked every time with the same job text shape.
2. Start-up 707 s: the chat that took 80.6 s to start (with hooks 80 s) and the two flow stages at 43 to 48 s were all in 15:57 and 10:56, when the drive was busy too.

## Not fixed, with the evidence

- `Board.BlockersFresh` stats every board.json before Work on or a move (76 s once, 29.6 s in all). A card of its own: it could take the stamps from the last pass, which already runs off the UI thread, and read only when the watcher saw a change.
- Model pick: a profile rule for `kind: flow` in `profiles.md` skips Haiku for the 46 flow-stage first turns (about 3 s each, 140 s here). That is a setting in the person's own file, not code.
- The remaining sync file calls in the table (a `CardDecision.Answer` write 17 s, `AgentStore.List` 12 s) are the same class: each is one call on a busy drive. `UiIo` is the tool for them.

## Before and after

Before: the numbers above. After: re-run `pwsh -File tools/perf/analyze.ps1` and `tools/perf/agents.ps1` on a stretch of use with this build and compare the `DiskSpace.Read`, `AgentFolder`, `ShownBoards.Save` and `DeleteFolder` rows and `Agents.Start`; it needs the installed copy rebuilt from this branch, which an agent can't do (publish closes its own host). The stall log keeps stacks, so a fixed call that is still on the UI thread shows up by name.
