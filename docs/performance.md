# Performance

How to find out what is slowing Darg down, and what the first trace found (WOR-0161). Darg is one process, so "renderer and main process" is one UI thread plus a thread pool; the tools below watch both.

## What is recorded

- **stalls.log** (WOR-0076): a heartbeat on the UI thread logs every gap over 200 ms with the named sections that ran in it, the time in none, and GC pauses. Since WOR-0161 a stall held over a second also gets the UI thread's stack, taken from another thread (`UiStacks`, a ClrMD snapshot of the process, so the app is never paused), up to 5 times per stall, indented under its line. A stack answers "in no section", which is layout, rendering, waits and unmeasured work. Since WOR-0301 a stall of 1.5 s or more says, under its line, how loaded the machine was (`machine at 1.1 s: commit 91%, 1.2 GB RAM free, 340 page reads/s, disk 0 D: queue 14 busy 100%, …`, from `MachineLoad`: GetPerformanceInfo and PDH counters, read at the watchdog's first look on a thread of its own, so a cold read of most of a second never delays the stack, or `as it was logged` when the watchdog couldn't; since WOR-0363, when a disk is over 90% busy, a second line names the three processes doing the most I/O, `disk I/O over 0.3 s: MsMpEng (4120) read 210 MB/s, write 0 KB/s, 900 hard faults/s; …`, then the one with the most hard faults a second if it isn't among them, from `ProcessIo`: two readings of Windows' process list (NtQuerySystemInformation, so no process needs opening) 0.3 s apart; its bytes count all of a process's I/O calls, network and devices too, and `analyze.ps1` prints it under the stall), and, when it has no stack, why (`no stack: …`: the snapshot hadn't come back, the watchdog was still busy with an earlier stall's, the watchdog's own thread didn't run so the whole process was held, or stacks are off). A snapshot that comes back after its stall ended is no longer dropped: it follows as `late stack for the stall logged at <time>: …, the snapshot took n s`. A snapshot that took 0.5 s or more says so in its heading. stalls.log is written off the UI thread.
- **perf.log** (WOR-0161): one line per minute in the instance folder: CPU in cores, working set, GC heap, gen2 collections, GC pause time, thread-pool size and queue, time the UI was held, and every top-level section and counted event with its time and count: board reloads, agent events, file watchers firing (`Watch.Board`, `Watch.Notes`, `Watch.Reports` and so on) and API calls (`Api work-on`). Memory climbing line after line is a leak; a section whose time keeps growing is the hotspot.
- **IPC**: Darg has no IPC between processes. Its equivalents are the API (`Api <command>` in perf.log), the agents' stream-json events (`Agent event <type>`) and file watchers.

## Profile it

Run a stretch of normal use with the extra logging, then read the logs.

```powershell
$env:DARG_PERF_SECONDS = 10   # a perf.log line every 10 s instead of 60
$env:DARG_STACK_MS = 300      # first stack after 300 ms held, instead of 1000
$env:DARG_STALL_MS = 100      # log stalls over 100 ms
& <install folder>\Darg.Desktop.exe   # or the debug build; use it as usual, then close it
pwsh -File tools/perf/analyze.ps1                             # the real instance
pwsh -File tools/perf/analyze.ps1 -Since '2026-11-20 18:00'   # from a time
```

`analyze.ps1` reads `stalls.log` and `perf.log` and prints the stalls of 1.5 s or more with a stack, a late stack or none (and why none), where the stacked ones were held, the longest with the machine's load, totals, the sections that held the UI longest, stalls per hour, the longest stalls, the CPU and memory trend, and the busiest watchers and API calls. For a repeatable run on a throwaway instance with fake agents: `pwsh -File tools/perf/load.ps1 -Cards 6 -Touch -Switch -StallMs 100`, then `pwsh -File tools/perf/analyze.ps1 -InstanceHome .shots/perf-home` (the stacks are in `.shots/perf-home/stalls.log`). `DARG_STACKS=0` turns the stack sampling off. The variables are listed in [getting-started.md](getting-started.md#environment-variables).

## First trace

Taken 2026-11-20 from two sources: Philip's real `stalls.log` (17 to 20 Nov, the installed copy, so no stacks and no perf.log yet) and a load run (6 fake agents, switching sections and agents).

### The real log

- **456 stalls, 206 s of a frozen window** in four days; median 331 ms, 23 over a second, worst 31 s. 179 s of it is in no section, 133 s in named ones.
- **Worst hours**: 20 Nov 01:00 (68 stalls, 168 s) and 05:00 (28 stalls, 94 s), 18 Nov 00:00 to 02:00 and 11:00. They coincide with many agents running at once.
- **Board.Reload** is the biggest named cost (36 s over 36 stalls, worst 30 s). Inside it `Agents.RefreshCards` took 25 s of a 27 s `Agent event TurnFinished` stall: a turn ending reloads the board, which refreshes the cards' agents, which reloads the board. A turn finishing blocks the window for as long as that takes with several agents live.
- **Notes.Reload** 24 s over 15 stalls (worst 12.7 s) and **Reports.Reload** 12 s (worst 10 s): both read their files on the UI thread on each watcher event, and agents write in those folders constantly. **Home.Glance** once took 9 s.
- **Stalls of almost exactly 10.1 s** at `Agent.Begin` (20 Nov 05:05 to 05:06, 18 Nov 00:33, 20 Nov 01:53): a 10 s timeout somewhere on the UI thread while an agent starts. The old log has no stack, so the cause is unknown; the next occurrence will name it.

### The load run

- **Switching to an agent holds the UI 0.6 to 1 s each time**, "in no section", with 270 to 360 ms of it GC and the GC heap jumping 42 to 132 MB over six switches. The stack is the layout pass building the whole transcript: `ContentPresenter.UpdateChild`, `TemplateContent.Load`, then `TextBlock` creation and style attachment for every entry. The transcript is an `ItemsControl` with a `StackPanel` inside a `ScrollViewer` (`AgentsView.axaml`), which is not virtualised, so a switch costs the whole transcript and a long-running agent makes it worse. This is the likely reason the app has got slower with use.
- **Agent events** cost about 0.3 ms each on the UI thread (`ToolResult` 99 ms over 300 in ten seconds) with 6 agents: 0.3 CPU cores, harmless alone, but all of it on the UI thread.
- **File watchers** fired about 12 times in ten seconds per watched folder while cards were being touched. Each firing restarts a debounce, so they are cheap; the reload they lead to is what costs.
- **Memory**: working set 146 to 348 MB over the run, GC heap 0 to 132 MB. Whether the real instance keeps climbing needs a day of perf.log.

### Hotspots, in the order to fix them

1. **Board.Reload and Agents.RefreshCards on the UI thread**, called from every `TurnFinished`: read the files off the thread and apply the result once; stop `RefreshCards` calling `Reload` back.
2. **Transcript not virtualised**: use a virtualising list, or cap and page the rendered entries, so a switch builds only what is on screen.
3. **Notes.Reload and Reports.Reload**: read off the UI thread, and only the files that changed.
4. **The 10 s stall at `Agent.Begin`**: read its stack from the next stalls.log.

Nothing in the app was changed for these beyond the logging; each is a card of its own.

## Second trace

Taken 2026-11-25 (WOR-0223) from Philip's real `stalls.log` and `perf.log` (and `perf.old.log`, which perf.log rolls into) from 21 Nov 00:00 to 25 Nov 16:00, now with UI-thread stacks, plus one load run for the transcript. No app code was changed. The section times below are **self time**: a section's time less the named sections inside it, so nested ones (`Board.Reload > Agents.RefreshCards > Board.Reload`) aren't counted twice. `analyze.ps1` adds up only the top-level sections, so its totals differ.

### Against the first trace

The first trace's figures (456 stalls, 206 s) were taken partway through 20 Nov; the same log read in full for 17 to 20 Nov gives the left column.

| | 17 to 20 Nov (4 days) | 21 Nov to 25 Nov 16:00 (4.7 days) |
|---|---|---|
| Stalls | 529 (132 a day) | 698 (150 a day) |
| Time frozen | 585 s (146 s a day) | 517 s (111 s a day) |
| Over 1 s | 77 (19 a day) | 96 (21 a day) |
| Median, longest | 405 ms, 30.9 s | 329 ms, 12.6 s |
| In no section | 390 s | 217 s |
| GC paused in stalls | 17.6 s | 31.2 s |

| Day | Stalls | Frozen | Over 1 s | Longest |
|---|---|---|---|---|
| 21 Nov | 48 | 52 s | 11 | 7.1 s |
| 22 Nov | 103 | 85 s | 15 | 11.3 s |
| 23 Nov | 158 | 183 s | 41 | 12.6 s |
| 24 Nov | 137 | 74 s | 17 | 8.1 s |
| 25 Nov (to 16:00) | 252 | 123 s | 12 | 10.6 s |

So the very long freezes are gone (nothing over 12.6 s, against 30.9 s), but the window still freezes for about two minutes a day, 20 times a day for over a second. The heavy hours are still the ones with many agents running (23 Nov 11:00 to 14:00, 25 Nov 00:00 and 14:00 to 16:00).

**What the stacks say.** 59 stalls were held long enough for a stack (240 s). In 54 of them (216 s) the UI thread was waiting on a file open or read (`CreateFile`, `ReadFile`, `NtQueryDirectoryFile`), and in nearly all of them Darg was reading a whole folder: every report, every card on every board, every artifact. Those folders grow every day (409 reports and 307 cards in this project now), and each open is probably slower still while parallel builds and test suites keep the disk busy (the worst hours line up with them, but nothing in the logs measures the disk). That is why Darg gets slower the longer it is used: the top five hotspots below are all the same mistake, a whole folder read on the UI thread.

**Memory over a day.** No leak. The two longest stretches without a restart or a working-set trim: 21 Nov 01:07 to 22 Nov 03:48 (26.7 h), working set flat at about 478 MB from 04:00 on, GC heap 271 MB; 24 Nov 01:17 to 22:07 (20.8 h), working set 65 MB after a trim, 593 MB by 04:17, flat, then 707 MB from 13:17 (max 771 MB), GC heap 93, 394, then 428 MB (max 492 MB), 101 gen2 collections. It steps up with use and stays flat when idle. The heap is three times the first load run's 132 MB, though, and GC pauses inside stalls doubled (31 s); the transcript (below) is the likely cause.

### The first trace's four hotspots now

1. **Board.Reload and Agents.RefreshCards: still there, worse.** About 100 s (82 s named over 321 stalls, plus 18 s of board-file reads outside any section), worst 6.0 s (a `TurnFinished`); it was 36 s. `RefreshCards` reads every card file on every board twice (`CardBoards`, `DoneCardIds`), and each agent it forgets calls `Board.AgentGone`, which reloads every row, which runs `RefreshCards` again: the log shows `Board.Reload > Agents.RefreshCards > Board.Reload` nested up to 10 deep (22 Nov 21:44, 4.7 s).
2. **Transcript not virtualised: still there, worse.** The real log can't separate it out: it sits in the 217 s in no section, where stalls under a second get no stack. A load run on 25 Nov (`load.ps1` instance, 4 fake chat agents of about 500 transcript entries each, switching between them 12 times) froze the window **1.6 to 2.7 s per switch**, about 40% of it GC; the GC heap went from 68 to 453 MB, with 18 gen2 collections and 7.1 s of GC pause in that one minute. It was 0.6 to 1 s per switch with the first trace's shorter transcripts.
   **Fixed (WOR-0230, 26 Nov):** the transcripts (Agents view, Fettle, a planner's chat on the Design page) use a `VirtualizingStackPanel`, so a switch builds only the entries on screen, and `StickToBottom` no longer takes the panel's changing extent estimate as content growing while the person reads further up. Measured with `pwsh -File tools/perf/load.ps1 -Cards 4 -Transcripts 500 -Switch -Rounds 3 -Section Agents -Wait 0 -StallMs 100 -Keep` (4 saved chat agents of 500 entries, each a text or a Read with a 4,000-character result, shown 12 times, 1.5 s apart; the app left open past the next perf.log minute, since closing it at once loses the last stalls). Before, on the same build with the old `StackPanel`: each `show` took 1.0 to 1.8 s to return and the twelve ran together into one 34.8 s stall; GC heap 418 MB, 22 gen2 collections, 8.3 s of GC pause in the minute. After: every `show` returned in 4 to 9 ms and no stall of 100 ms or more fell among the switches; GC heap 96 MB, 2 gen2, 179 ms of GC pause. Scrolling the open transcript from its newest entry to its first through UI Automation (`-Scroll`, 21 jumps of 5%) held the window 125 ms at most. **Reworked (27 Nov):** QA found that paging or wheeling up to the start of a long transcript reached the first entry with blank space above it and the scrollbar short of the top, then threw the view forward (to Step 80, or Step 19): `VirtualizingStackPanel` keeps the positions it guessed for entries it hasn't built and walks up from them by measured heights, so with short replies and tall Read results the first entry was built far down the list (226,513 px in `TranscriptTests`). The transcripts now use Darg's own `TranscriptPanel`, which places every entry by the heights above it (measured ones as measured, the rest guessed from the average), so the first entry is always at the top, and lets the scroll presenter's anchoring keep what is on screen in place as guesses are replaced; `StickToBottom` now judges the person's scrolling from each change of the offset, leaving out the presenter's, since the two netted out in one `ScrollChanged` and sent a reader paging up back to the end. Same load run (`-Keep`, not `-Scroll`): every agent `show` returned in 4 to 11 ms (one 91 ms), and the stalls among the twelve switches were 123 ms and 157 ms (none other over 100 ms), under the card's 300 ms; the GC heap wasn't read this run. Run three more times on 29 Nov after rebasing: every `show` returned in 4 to 10 ms (two of 56 and 101 ms, the first switches of a run); the worst stall among the switches was 108 ms in two runs and 388 ms once (half a second after a switch, in no section, no GC), so the card's 300 ms holds except for that one; the 230 to 520 ms stalls in each run came at start-up, before the switches; GC heap 102 MB, 1 gen2, about 240 ms of GC pause in the minute of the switches. QA's UI Automation scripts on that window: Page Up reached Step 0 at 0% after 180 pages, never going forward, and stayed on it; 670 small steps up from Step 20 never went forward and landed on Step 0 at 0%; scrolled to the bottom it followed a streaming reply (100% on all 12 samples), and reading the middle it stayed on Step 129 while the reply grew. **Reworked again (29 Nov):** Philip found the scrollbar thumb too unsteady on a chat of short lines then tall replies (2.7% of the bar at the newest entry, 0.3% a little way up, 1.3% at the first, its position jumping from 83% to 41% as the text scrolled steadily), because the extent was the sum of guessed heights. `TranscriptPanel` now measures the entries off screen while the app is idle (8 ms slices at Background priority, each entry built, measured and given back within the slice, the heights taken into the extent every 250 ms), and guesses an entry not yet measured from its own kind meanwhile. On that chat in the real window (QA's `thumb-shots.ps1`): 1.285% at the bottom, smallest and top, the position stepping 82.8, 65.6, 48.3, 31.1, 13.9%; on the load run's chat 0.555% on every one of 180 pages, never moving down the bar. Same load run: every `show` returned in 4 to 17 ms (one 54 ms, the section's first show), and no stall of 100 ms or more fell among the twelve switches (109 to 187 ms at start-up, before them).
3. **Notes.Reload and Reports.Reload: still there, Reports worse.** `Notes.Reload` 29.1 s (24 s before), `Reports.Reload` 33.4 s (12 s before), and the same whole-folder report read now also runs from starting work and from the API's `card` (hotspot 2 below).
4. **The 10 s stall at `Agent.Begin`: has not recurred, and has a likely cause.** `Agent.Begin`'s worst since 21 Nov is 157 ms. Seven stalls on 17 to 20 Nov held 10.0 to 10.3 s "in no section", five of them right after `AgentSession.Start`, which matches `AgentStore.Flush`'s `Task.Wait` of 10 s; `AgentStore.List` and `Delete` both wait that way. The same wait has a stack now: 25 Nov 14:46, 8.2 s, `MascotViewModel.Retitle > ListChats > AgentStore.List > AgentStore.Flush > Task.Wait`. Likely why it runs to the timeout (from the code, not reproduced): `WriteWaiting` loops until nothing is waiting, so while agents keep saving, the writer task never finishes.

### Hotspots, ranked by time frozen

| # | Hotspot | Frozen, 21 to 25 Nov | Worst | Stack | Suggested fix | Card |
|---|---|---|---|---|---|---|
| 1 | Board reload chain: `Board.Reload`, `BoardStore.Load`, `Agents.RefreshCards`, `Board.Apply` | ~100 s, 321 stalls | 6.0 s | `BoardViewModel.Reload > BoardStore.Load > ReadCards > ReadFile`; also `AgentViewModel.set_State > BoardViewModel.ReloadAll` | Read the boards off the UI thread once per change and apply the result; let `RefreshCards` use them; stop `AgentGone` reloading every row from inside `RefreshCards` | WOR-0227 |
| 2 | Every report read to find one card's: `CardPrompt` (Work on), `Reports.Reload`, API `card` | ~96 s (40.7 + 33.4 + 22.2) | 11.3 s | `CardIndex.ReportsFor > ReportStore.List > File.ReadAllText`, from `BlockedStart.PromptLines`, `MainViewModel.OneCard`, `ReportsViewModel.Reload` | Read only the card's own files (the id is in the name); reload the Reports list off the UI thread, changed files only | WOR-0228 |
| 3 | `Board.BlockIndex` (new) | 53.6 s, 270 stalls | 10.6 s | `BoardViewModel.BlockIndex > CardIndex.Read > BoardStore.Load > ReadCards > CreateFile` | Build it from the boards already read, or update only the board that changed; never read card files for it on the UI thread | WOR-0229 |
| 4 | `Artifacts.Refresh` (new) | 34.8 s, 17 stalls | 7.2 s | `ArtifactsViewModel.Refresh > ArtifactStore.List > NtQueryDirectoryFile` | List the artifacts off the UI thread | WOR-0231 |
| 5 | `Notes.Reload` | 29.1 s, 31 stalls | 4.0 s | `NotesViewModel.Reload > NoteStore.TicketStatuses > BoardStore.ReadCards`; `NoteStore.SyncArchive > NoteStore.List` | Reload off the UI thread; on a board change (`Watch.NotesBoards` fired 2,633 times) reread only the ticketed cards | WOR-0231 |
| 6 | Agent transcript not virtualised | not separable; 1.6 to 2.7 s a switch in the load run | 2.7 s | `ContentPresenter.UpdateChild`, `TemplateContent.Load`, style matching under a `StackPanel` measure | A virtualising panel, or the newest entries with "show earlier" (done: virtualised, no switch over 100 ms, see above) | WOR-0230 |
| 7 | `Agents.Start` | 9.0 s, 83 stalls | 1.6 s | none (all under a second) | Add sections inside it to see what costs 100 to 600 ms a start, then move that off the UI thread | |
| 8 | `AgentStore.List` / `Delete` waiting on the writer | 8.2 s now; about 70 s on 17 to 20 Nov | 10.3 s | `AgentStore.List > Flush > Task.Wait` | Merge waiting records into `List` from memory; drop a waiting save in `Delete` without waiting | WOR-0232 |
| 9 | `gh` run on the UI thread when Setup opens (new) | 5.0 s, 2 stalls | 3.8 s | `ProjectSetup..ctor > GitHub.Accounts > GitHub.Run > WaitHandle` | Load the accounts in the background | |
| 10 | Smaller: `Home.Glance` 3.7 s, `ImagePaths.Find` on a tool result 2.8 s, `BoardStore.Move` 2.4 s, `PlanStore.Edit` 1.5 s | 10 s | 2.8 s | file reads and writes, as above | Off the UI thread when each is next touched | |

The transcript is ranked by what could be measured; with long-running agents, switching between them twenty times a day would be 40 s or more, so it may well belong higher. Hotspots 1, 2 and 3 are about 250 s of the 517 s, and none of the top five needs anything new: each is a folder read moved off the UI thread, or not done at all.

### Hotspots 4 and 5, fixed (WOR-0231, 26 Nov)

Both sections now read through `BackgroundRead` (Desktop): the folder is read on the thread pool, one read at a time with a burst of watcher events folded into one more, and the result is shown on the UI thread in one go. So `Artifacts.Refresh` and `Notes.Reload` in stalls.log now time only the showing, not the reading. The notes wall reads in one call, `NoteStore.ReadWall` (notes, archive, columns, width, archive sync), and asks `NoteStore.TicketStatuses` for its tickets' cards alone, opening only the files named for them. The board watcher (`Watch.NotesBoards`, still counted on every event) reloads the wall only when a changed file is one of those cards, so most board changes now read nothing. Home's artifact tile takes the Artifacts section's last read rather than listing the folder every 3 s (part of hotspot 10's `Home.Glance`). `FileReads` in Core says on which thread each of these folder reads ran; `OffThreadReloadTests` fails if one runs on the UI thread.

Checked (WOR-0247, 8 Dec). A week of stalls.log can't be read in one go: stalls.log and perf.log each start again past 1 MB, keeping one `.old.log`, and with a dozen agents stalls.log fills in hours. On 8 Dec at 07:11 stalls.log and stalls.old.log went back only to 7 Dec 16:20, and `analyze.ps1` reads stalls.log alone, so `-Since` reached back a few hours whatever date it was given. perf.log and perf.old.log went back further, to 4 Dec 14:21, and each minute's line gives every top-level section's total time in that minute, so a minute totalling under 200 ms had no call of it over 200 ms. Every copy writing them held the fix: the installed copy was updated from the ⟳ menu on 4 Dec 10:32 and is now `b30ebf0` (built 5 Dec 15:21), and the live copy runs the branch.

First half, 4 Dec 14:21 to 8 Dec 07:11 (3.7 days, perf.log and perf.old.log): `Notes.Reload` ran 165 times in 41 minutes, 193 ms in all, its worst minute 54 ms (16 calls, 7 Dec 00:04); `Artifacts.Refresh` ran 245 times in 139 minutes, 28 ms in all, its worst minute 8 ms (4 calls, 5 Dec 02:00). So no stall of either over 200 ms. In the stalls the logs still held (7 Dec 16:20 to 8 Dec 07:11) neither is named but once, `Artifacts.Refresh 1` ms inside a 2.7 s stall that was `Agents.Follow`'s. Second half (WOR-0247, 26 Dec): the same read over 8 Dec 07:11 to 26 Dec 02:48 (perf.old.log, perf.20261217-061906.old.log and perf.log), 17.8 days with the installed copy (updated from the ⟳ menu on 4 Dec, again on 11 and 12 Dec, and on 26 Dec at `ca39e9b`) holding the fix throughout. `Notes.Reload` ran 212 times in 47 minutes, 173 ms in all, its worst minute 40 ms (2 calls, 13 Dec 16:22); `Artifacts.Refresh` ran 1,006 times in 337 minutes, 762 ms in all, its worst minute 39 ms (43 calls, 13 Dec 17:21). stalls.log (8 Dec 03:02 onwards, from `stalls.20261226-002212.old.log` and `stalls.log`) names `Notes.Reload` in no stall and `Artifacts.Refresh` in one: 13 Dec 16:46, 1,969 ms, of which `Artifacts.Refresh` was 2 ms and 1,967 ms was "in no section". Its UI-thread stack was `NativeWebView.OnAttached > WebViewAdapter.CreateFactory` (the Artifacts web view being made as the section first showed), with D: 100% busy at queue 6 while two test hosts ran. So over the whole period, 4 Dec to 26 Dec, **0 `Notes.Reload` and 0 `Artifacts.Refresh` stalls over 200 ms**, the worst of each being 54 ms and 8 ms a minute (first half) and 40 ms and 39 ms a minute (second half). The one 2 s stall is the web view's creation, not the section; it was WOR-0555.

**The web view's creation can't be moved off the UI thread (WOR-0555, 26 Dec).** `NativeWebView` is made when the control is attached to the visual tree (`OnAttached` calls `WebViewAdapter.CreateFactory`), inside Avalonia's own web view package; Darg has no hook between the attach and the factory, and the underlying WebView2 control has to be created on a UI (single-threaded apartment) thread, so a pool thread can't make it. Making it earlier, on an idle moment after start, would only move the same hold to a time nobody asked for, and cost every start (and every project that never opens Artifacts) what one section's first show costs now; the other two web views (Plugins, Preview) are made the same way. The hold is mostly the WebView2 runtime loading from disk, so it grows with a busy drive: 1,967 ms once in 22 days, with D: 100% busy at queue 6 and two test hosts running, and no other stall of it in the logs. Left as it is; if it shows again in stalls.log with a stack that isn't `CreateFactory`, that is a new finding.

### Hotspot 1, fixed (WOR-0227, 26 Nov)

The board's reloads that anything but the person's own click asks for (the board watcher, `ReloadAll` from an agent's state change, the API) are now one pass for the whole section: every board read once on a pool thread, every row applied in one go, `Reloaded` raised once, and a pass asked for while one reads makes one more, not one each. `RefreshCards`, `CardBoards`, `DoneCards`, `DoneCardIds` and the cut-off check answer from that read (`ProjectBoards` in Core) and read no file, and a forgotten agent only redraws the tiles from memory, once per burst, so `RefreshCards` no longer reloads the board inside itself. A click that writes a board (a move, a column edit) still reads that one board on the UI thread, so the result shows at once, and then hands the rest to a pass.

`pwsh -File tools/perf/load.ps1 -Cards 6 -StallMs 100` on a copy of this repo's Main board (245 cards, the six first by id open), as the six fake turns ended together:

- before: an 874 ms stall, `Board.Reload > Agents.RefreshCards > Board.Reload` nested three deep (670 ms in `Board.Reload`, 488 ms in `RefreshCards`), plus a 179 ms one;
- after: stalls of 113 and 252 ms, almost all of it "in no section" (layout and rendering), 17 ms in `Board.Apply`, and no `Board.Reload > Agents.RefreshCards > Board.Reload` line.

`BoardReloadTests` checks it with four QA agents finishing at once (a QA agent's state change reloads the board, so on the old code it re-entered every time) and four work agents (whether the old code re-entered there depends on timing: it did on one of two runs). `Board.BlockIndex` still reads every board on the UI thread inside `Board.Apply` after each pass (44 ms in the run above): that is hotspot 3, WOR-0229.

### Hotspot 3, fixed (WOR-0229, 26 Nov)

`Board.BlockIndex` no longer reads anything. The blocker lookup is kept per board and built from boards already in memory (`CardIndex.Cards`): when a reload pass lands it takes every board the pass read off the UI thread, and when a click reads one row's board it takes that board, leaving the others as they were. A `board.json` changing on a board no row shows asks for a pass (500 ms after the changes settle), so a blocker moving there still updates the tile. Starting work (Work on, Work All, the API's `work-on`, the card panel's Blocks list) still checks blockers as they are now, but reads again only a board whose `board.json` write time or length differs from the one the pass recorded before reading it, which in the usual case is none.

`pwsh -File tools/perf/load.ps1 -Cards 6 -StallMs 100` on a copy of this repo's boards (10 boards), after WOR-0227: one stall, 723 ms in `Agents.Start` (not this), and no `Board.BlockIndex` or `Board.BlockersFresh` in it. At `-StallMs 20`: 708 stalls, none with either in it. `BlockedByTests.Reloading_one_board_leaves_the_other_boards_card_files_alone` fails if a reload reads another board's card files on the UI thread.

### Starting an agent on a busy D: (WOR-0342, 7 Dec)

stalls.log on 6 Dec held the window 27.8 s at 08:54 and 13.4 s at 08:57 as a flow's first stage and a resume started. The
UI thread's stack was in `McpServers.ReadObject` reading the plugin manifests for `PluginServers`, blocked in `CloseHandle`,
called from `Agent.Begin`: the flags worked out on the pool as the agent was made (WOR-0318) weren't in yet, so Begin
worked them out again inline. Now everything a session's start needs from the disk (its MCP flags, a resume's fresh args,
a Fettle chat's `InstanceConfig.Load` and briefing, a spare's key files, whether its folder is here, the folder's default
model) is a `Launch` made on the pool (`AgentViewModel.PrepareLaunch`), and Begin waits for it showing "Starting…",
holding what is sent meanwhile; `LaunchOffUiTests` holds the probe 1.5 s and fails if a start waits for it.

What saturated D: D: is disk 0, a 2 TB 7200 rpm SATA hard drive (ST2000DM008); C: is the NVMe. At both stalls it was
96 to 100% busy with 900 to 1350 hard page faults a second and 22 GB of RAM free, while Darg ran no other agent (the 08:54
agent was the first since the night), so the load wasn't Darg's: it is what reads big files mapped into memory look like
(a model loaded from `D:\SD-Models` does). Once agents run, their own worktrees, builds, NuGet reads (`D:\nuget`) and test
suites land on the same drive, so a seek-bound disk is the normal state with several agents at work, and the rule stands:
nothing on the UI thread touches D:. What is left in `Agents.Start` on a busy drive is `ForgetReplacedBy` (each Forget's
`AgentStore.Delete` waits up to `UiIo.Wait`, 150 ms), now its own section, `Agents.ForgetReplaced`.
