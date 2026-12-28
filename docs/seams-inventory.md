# Seams inventory (SEA-0002)

Read-only record of what the code and the tests look like today, taken before any seam is built or any test is removed (story SEA, card SEA-0002). Branch `sea-0002`, commit of `a1720a7`. Nothing in `src/` or `tests/` was changed.

## How this was made, and how far to trust it

- **Source calls** are regex counts per file (`src/Darg.Core` 156 files, `src/Darg.Desktop` 113 files), not a call graph: a count is the number of matching spots in the file, so it over-counts where one pattern matches twice and under-counts a call made through a helper in another file. The patterns per kind are listed under [Kinds](#kinds). A `git` count includes `Repo.*` helper calls and the string "git", so use the **start-site table** below for exact git process starts (that one was read by hand).
- **Status marks** in the per-file tables are set per file and kind, not per call: `H` the file's calls for that kind can be replaced by a static hook, `E` they can be replaced by pointing an environment variable at a fake program (`CLAUDE_PATH`, `GH_PATH`), `I` an interface exists, `-` nothing. A file marked `H` may still have a call that bypasses the hook (named where known).
- **Test classes** (`tests/Darg.Core.Tests` 171 files, `tests/Darg.Desktop.Tests` 182 files, 1,874 tests: 1,308 + 566) are listed in the appendix with what they own and what else they touch. "Owns" is derived: the source type whose name the test file's name starts with, else the type it references most, and was corrected by hand for the 100 or so files where that picked a word like `Start` or `Card`. "Also uses" is from patterns in the test text (see [Test flags](#test-flags)); it is a file-level flag, so a class with 12 tests where one touches git is marked git.
- **Duplicates** are from reading test method names (not every body) in the 60-odd classes that share an owner or a file name across the two projects, then confirming the clear ones. Treat each as a claim to check when its card is cut.
- Every Desktop test starts the real `MainWindow` (Avalonia headless, Skia) on its own instance; that is not repeated as a flag in the appendix.

## Summary

Source files with at least one outside call: Core 114 of 156, Desktop 73 of 113 (the rest are pure or hold only view code).

| Kind | Core hits (files) | Desktop hits (files) | Has a seam today |
|---|---:|---:|---|
| files | 907 (87) | 142 (35) | Three readers only (`DiskSpace.Reader`, `MachineLoad.Reader`, `MemoryCharge.Reader`) and four log-file paths (`AgentTimings`, `Perf`, `Stalls`, `InstalledRebuild`). Everything else is real files; tests use real temp folders. |
| process | 92 (24) | 39 (17) | `GitRunner.UseGit` and `SyncRound.UseGit` (git only), `Agent.LeftBehind` (what to kill), `AgentsViewModel.OpenInShell`. Claude and gh are swapped by environment variable to a fake program. The 17 `UseShellExecute` opens in Desktop and Core are behind `IShellOpen` (WOR-0496). |
| clock and timers | 142 (48) | 185 (48) | One: `AgentsViewModel.ResetClock`. Timers are real everywhere; tests poll with `Until` and shorten intervals through `DARG_*` variables read at start. |
| network | 43 (6) | 1 (1) | `RemoteHost.PortOverride` is gone (WOR-0497: `IRemoteListening`, `IHttpHosting`); the artifact server takes any free port; ntfy is faked by a real local server (`FakeNtfy`). |
| environment | 80 (30) | 17 (10) | `UserHome` is the one door for `~/.claude`; `DARG_HOME` / `DARG_INSTANCE` pick the instance. `Sandbox` sets and clears variables for the whole test process. |
| git | 217 (26) | 22 (9) | See the start-site table: eight places start git. |
| gh / glab | 32 (6) | 2 (1) | `IHubCli` (`HubCli.cs`, adapter `Adapters/ProcessHubCli`, fake `FakeHubCli`; WOR-0497) for gh, glab and the git calls `GitHub` makes; `GH_PATH` still picks the fake program in the adapter. `GitHub.UseGh` is gone. |
| claude | 12 (7) | 3 (2) | `CLAUDE_PATH` points at `tools/perf/fake_claude.py`; no interface. |
| file watchers | 2 (1) | 26 (11) | None. |
| UI dispatcher | 1 (1) | 244 (57) | None; toasts are behind `IToasts` (WOR-0496). |
| other features (fan-out) | see column in the tables | | Types of another source file referenced; the highest are `AgentsViewModel` (88 other files), `MainViewModel` (79), `BoardViewModel` (47), `MainViewModel.Api` (46), `MascotViewModel` (37) in Desktop and `SyncRound` (28), `AgentStore` (23), `Agent` (20), `Instance` (20) in Core. |

**Interfaces that exist** in the two source projects: `ISampleSource` (dictation audio, `Views/Dictation.cs`), `IPictureTarget` (`ViewModels/PictureAttachments.cs`), `IPending` (a marker, `AgentsViewModel.cs`). `Darg.Mobile` has `IVoiceInput` and `IPolled`. None stands in for an outside system except `ISampleSource`. Every other seam is a static member or an environment variable.

## Git: where it starts

Exact, by hand. Eight places start a `git` process; `Repo` is not one of them (it calls `GitRunner`).

| Start site | File | Timeout | Retry when git never ran | Test seam | Sets `GIT_TERMINAL_PROMPT=0` |
|---|---|---|---|---|---|
| `GitRunner.RunWith` | `Darg.Core/GitRunner.cs` | 60 s default, per call | `Read` only (`StartFailure.Pauses`) | `GitRunner.UseGit` (async-local path) | yes |
| `SyncRound.RunGit` | `Darg.Core/SyncRound.cs` | `GitWait` 60 s | `Step` / `Died` (own copy) | `SyncRound.UseGit` (own async-local) | yes |
| `CardTravel.Git` | `Darg.Core/CardTravel.cs` | 30 s, 2 min for talking to a remote | none | none (a test hands `CardBranchAt.Git` a `RecordingGit`, which counts starts, SEA-0005) | only through `Repo.Talk` |
| `PlanCommits.Run` | `Darg.Core/PlanCommits.cs` | 60 s | `Died` (own copy) | `PlanCommits.StandIn` (async-local, returns output) | yes |
| `LeavingDargStep.Git` | `Darg.Core/LeavingDargStep.cs` | 30 s | none | none | not seen |
| `DecisionReport.GitLines` | `Darg.Core/DecisionReport.cs` | 15 s | none | none | not seen |
| `CardWait` (installed-copy check) | `Darg.Core/CardWait.cs` | 10 s | none | none | not seen |
| `AutoSync.HasChanges` | `Darg.Desktop/ViewModels/AutoSync.cs` | 30 s | none (a start failure answers "changes") | none | not seen |

Wrappers over those: `SettingsRepo.Git` / `GitAs` call `CardTravel`, and add their own `Twice` retry and `SettingsRepo.StandIn`. `GitRunner` is used by `Repo` (2 calls), `DargBranch` (19), `CardRenumber` (5), `BoardSync` (4), `CardWorktree`, `LiveCopy`, `SyncRound` (one `cat-file`). Five different timeouts and four copies of "a git that never ran is run again" (`GitRunner.Read`, `SyncRound.Step`, `PlanCommits.Git`, `SettingsRepo.Twice`); `LeavingDargStep`, `DecisionReport`, `CardWait`, `AutoSync` and `CardTravel` have none, and the `UseGit` hooks do not reach them.

## Static hooks and swaps that exist

| Hook | File | Scope | Replaces | Used by tests |
|---|---|---|---|---|
| `GitRunner.UseGit(path, wait)` | `GitRunner.cs` | async-local | git executable | `RepoGitDiesTests`, `RepoGitHeldTests`, `CardWorktreeTests` |
| `SyncRound.UseGit(path, wait)` | `SyncRound.cs` | async-local | git executable in a round | `SyncRoundGitDiesTests`, `SyncRoundGitLocksTests` |
| `PlanCommits.StandIn` | `PlanCommits.cs` | async-local | one git call's result | `PlanCommitsTests` |
| `SettingsRepo.StandIn` | `SettingsRepo.cs` | async-local | one git call's result | `SettingsRepoTests` (Desktop) |
| ~~`GitRunner.Started` / `Processes`~~ (gone, SEA-0005) | `RecordingGit` (tests) and `ProcessGit`'s started callback | an `IGit` handed in | observe git starts | `SyncRoundGitCountTests`, `CardTravelTests`, `LeavingPushTests`, `DargBranchTests` |
| `SyncRequest.BeforeMerge` | `SyncRound.cs`, `DargSync.cs` | per request | write a file mid-round | `SyncRoundTests`, `BoardSyncTests` |
| `MemoryCharge.Reader` | `MemoryCharge.cs` | process-wide static | commit charge reading | `AgentCapTests` (Desktop), `Sandbox` |
| `DiskSpace.Reader` | `DiskSpace.cs` | process-wide static | free space | `AgentCapTests` (both), `Sandbox` |
| `MachineLoad.Reader` | `MachineLoad.cs` | process-wide static | disk and memory load | `Sandbox` |
| `AgentsViewModel.DiskPaths` | `AgentsViewModel.cs` | process-wide static | which folders count for disk | `AgentCapTests` (Desktop) |
| `AgentsViewModel.ResetClock` (WOR-0544: gone; `DesktopSeams.Clock`) | `AgentsViewModel.cs` | the seams' `TimeProvider` | the clock for usage resets | `AutoContinueTests`, `QueueTests` (`DargApp.Clock.Shift`) |
| `Agent.LeftBehind` (WOR-0544: now `AgentSession.IsLeftBehind`, pure) | `Agent.cs` | method | which leftover processes to end | `ChildProcessesTests`; `AgentCleanupTests` wraps its launcher |
| `ChildProcesses.Reading` / `StrayLooked` | `ChildProcesses.cs` | internal static | process table | `ChildProcessesTests` |
| `AgentTimings.LogFile`, `Perf`, `Stalls`, `InstalledRebuild` log paths | each | process-wide static | log file location | `PerfTests`, `StallTests`, `ProcessIoTests`, `Sandbox` |
| `AgentStore.OnRead`, `BeforeWrite`, `BeforeDelete`, `OnTokens`, `BeforeAttempt` (WOR-0544: `IAgentStoreProbe`, passed to the calls) | `AgentStore.cs` | parameter | observe or interrupt a save | `AgentStoreTests` (`FakeAgentStoreProbe`) |
| `RemoteHost.PortOverride` (gone, WOR-0497) | `PhoneViewModel.cs` | process-wide static | port | `Sandbox` |
| `Dictation.SourceFactory`, `AfterLoad` | `Views/Dictation.cs` | process-wide static | audio source | `DictationTests` |
| `BoardViewModel.CategorySuggest` (WOR-0544: `IStoryGuess`, `DesktopSeams.StoryGuess`) | `BoardViewModel.States.cs` | seams | Haiku category pick | `InboxStartTests` |
| `MarkdownView.OpenCard`, `OpenAgent`, `OpenDoc`, `FindFile`, `IsCardPrefix` (WOR-0544: `IMarkdownLinks`, `MarkdownView.LinksProperty`) | `Views/MarkdownView.cs` | inherited attached property | navigation callbacks (wiring, not a test seam) | set by `MainWindow` |
| `FileReads.Reading`, `McpServers.Reading` / `Writing`, `Reports.Opened`, `Pipes.Failed` | each | static events | observe reads | `CardsOffUiTests`, `McpPickTests` and others |

Environment swaps: `CLAUDE_PATH` (fake claude, python), `GH_PATH` (fake gh), `DARG_HOME` / `DARG_INSTANCE` (instance folder), `CLAUDE_CONFIG_DIR` (via `UserHome`), `DARG_SYNC_*` and `DARG_STALL_MS`, `DARG_PERF_SECONDS`, `DARG_REMOTE_PORT` (shorten timings or move a port; read as the app starts). 33 distinct names appear as string literals in source.

Two hazards the hooks share: the process-wide statics are shared by every test in a shard (hence `Sandbox` setting them and `PerAssembly` isolation), and the environment is global, so a test that clears `DARG_*` mid-run affects any test running beside it (the reason `RemoteHost.PortOverride` exists).

## Kinds

Patterns used (counts are matches): process = `Process.Start`, `ProcessStartInfo`, `Pipes.Start`, `.Kill(`, `ChildProcesses.`; files = `File.*`, `Directory.*`, `FileInfo`, streams, temp path; clock = `DateTime.Now/UtcNow/Today`, `Stopwatch`, timers, `Task.Delay`, `Thread.Sleep`; network = `HttpClient`, listeners, sockets; env = `Get/SetEnvironmentVariable`, `GetFolderPath`, machine and OS checks; git, gh, claude as named; watcher = `FileSystemWatcher`; ui = `Dispatcher.UIThread`, `Avalonia.Threading`, `InvokeAsync`. Marks: `H` hook, `E` environment swap, `I` interface, `-` nothing.

## Per file: Darg.Core

| File | lines | outside calls (kind count·status) | other features used |
|---|---:|---|---:|
| `Agent.cs` | 720 | proc 11·H; file 6·-; clock 6·-; env 10·E; claude 6·E | 20 |
| `AgentPictures.cs` | 190 | file 19·-; clock 1·-; env 1·-; git 1·- | 10 |
| `AgentShell.cs` | 44 | env 1·- | 2 |
| `AgentStore.cs` | 687 | file 19·-; clock 4·- | 23 |
| `AgentTimings.cs` | 290 | proc 1·-; file 1·H; clock 6·- | 7 |
| `AgentWorktrees.cs` | 359 | file 27·-; clock 3·-; env 1·-; git 7·H | 9 |
| `ArchivedBoards.cs` | 56 | file 6·- | 4 |
| `Artifacts.cs` | 507 | file 26·-; net 16·-; env 1·- | 13 |
| `Board.cs` | 923 | file 44·-; clock 10·- | 19 |
| `BoardSync.cs` | 184 | file 5·-; git 7·H | 9 |
| `BurstWriter.cs` | 132 | clock 6·- | 1 |
| `CardDecision.cs` | 308 | file 4·-; clock 1·-; claude 1·E | 5 |
| `CardFileCache.cs` | 85 | file 3·-; clock 2·- | 6 |
| `CardImprover.cs` | 66 | file 1·- | 5 |
| `CardIndex.cs` | 197 | file 7·- | 5 |
| `CardLinks.cs` | 75 | file 1·- | 2 |
| `CardQueue.cs` | 618 | file 5·- | 10 |
| `CardRenumber.cs` | 256 | file 27·-; clock 5·-; git 5·H | 16 |
| `CardStates.cs` | 124 | file 4·- | 4 |
| `CardTravel.cs` | 241 | proc 3·-; file 4·-; git 31·-; gh 3·- | 11 |
| `CardWait.cs` | 284 | proc 3·-; file 10·-; env 6·-; git 1·- | 7 |
| `CardWorktree.cs` | 103 | file 6·-; env 2·-; git 6·H | 7 |
| `ChatTitle.cs` | 55 | claude 1·E | 1 |
| `ChildProcesses.cs` | 686 | proc 10·-; file 1·-; clock 7·-; env 8·- | 8 |
| `ClaudeDraw.cs` | 117 | proc 4·-; file 4·-; net 1·-; env 1·- | 3 |
| `CloneLocation.cs` | 53 | file 6·-; gh 1·- | 5 |
| `ColumnSort.cs` | 168 | file 5·-; clock 2·- | 4 |
| `ColumnWidths.cs` | 99 | file 4·- | 1 |
| `ContextFiles.cs` | 64 | file 3·- | 3 |
| `Copies.cs` | 55 | proc 1·-; file 1·- | 2 |
| `CutOffTurn.cs` | 27 | file 1·- | 4 |
| `DargBranch.cs` | 515 | file 45·-; git 21·H | 9 |
| `DargRemote.cs` | 218 | git 4·H; gh 8·- | 8 |
| `DargSync.cs` | 103 | clock 2·- | 14 |
| `DecisionReport.cs` | 283 | proc 3·-; file 15·-; clock 1·-; git 4·- | 12 |
| `DefaultContext.cs` | 86 | file 5·- | 7 |
| `DocLinks.cs` | 232 | file 16·-; env 2·- | 2 |
| `ExitLog.cs` | 130 | proc 2·-; file 6·-; clock 1·- | 3 |
| `Flow.cs` | 273 | file 11·- | 8 |
| `GitHub.cs` | 455 | proc 3·H; file 6·-; clock 7·-; env 1·-; git 5·-; gh 14·H | 11 |
| `GitLab.cs` | 81 | proc 3·- | 5 |
| `GitRunner.cs` | 142 | proc 3·H; clock 2·-; git 2·H | 9 |
| `Haiku.cs` | 96 | proc 5·E; file 2·- | 5 |
| `HeldFile.cs` | 30 | clock 3·- | 0 |
| `ImagePaths.cs` | 34 | file 1·- | 0 |
| `InstalledRebuild.cs` | 194 | file 15·H; clock 2·- | 6 |
| `Instance.cs` | 363 | proc 2·-; file 21·-; env 5·- | 20 |
| `LastProject.cs` | 212 | file 13·-; clock 5·- | 6 |
| `LeavingCheck.cs` | 374 | git 8·H | 16 |
| `LeavingDargStep.cs` | 142 | proc 3·-; git 14·- | 11 |
| `LeavingRun.cs` | 31 | env 1·-; git 1·- | 7 |
| `LeavingWait.cs` | 79 | clock 3·- | 2 |
| `LiveCopy.cs` | 72 | env 3·-; git 5·H | 4 |
| `LogKeep.cs` | 62 | file 9·-; clock 1·- | 0 |
| `Machine.cs` | 87 | file 4·-; clock 1·-; env 4·- | 1 |
| `MachineLoad.cs` | 147 | clock 1·-; env 1·H | 3 |
| `McpServers.cs` | 411 | file 8·-; clock 2·-; env 1·- | 8 |
| `MemoryCharge.cs` | 77 | env 1·H | 3 |
| `MessageImages.cs` | 77 | file 3·- | 3 |
| `MissingRepos.cs` | 70 | file 3·- | 6 |
| `Mistakes.cs` | 178 | file 5·- | 4 |
| `ModelProfiles.cs` | 486 | file 9·-; clock 1·-; claude 1·E | 11 |
| `NewInAttention.cs` | 145 | file 4·- | 5 |
| `Notes.cs` | 444 | file 29·-; clock 2·- | 9 |
| `PathTokens.cs` | 229 | env 1·- | 6 |
| `Perf.cs` | 73 | clock 1·- | 5 |
| `Pictures.cs` | 47 | file 5·- | 0 |
| `PlanCommits.cs` | 128 | proc 3·H; clock 3·-; git 9·H | 8 |
| `PlanNeeds.cs` | 60 | file 1·- | 5 |
| `Planner.cs` | 450 | file 9·- | 6 |
| `PlanRefs.cs` | 327 | file 5·- | 7 |
| `Plans.cs` | 691 | file 11·- | 10 |
| `Plugins.cs` | 171 | proc 2·-; file 5·-; clock 2·-; env 1·- | 3 |
| `Preview.cs` | 148 | proc 4·-; file 4·-; net 1·-; env 1·- | 4 |
| `ProcessIo.cs` | 128 | clock 3·-; env 1·- | 3 |
| `ProjectData.cs` | 603 | file 72·- | 16 |
| `ProjectDetect.cs` | 268 | file 12·-; git 4·H | 8 |
| `ProjectFile.cs` | 268 | file 11·- | 6 |
| `ProjectHome.cs` | 46 | file 3·- | 1 |
| `Push.cs` | 373 | file 11·-; clock 2·-; net 2·- | 7 |
| `QaWorktrees.cs` | 82 | file 4·-; git 6·H | 6 |
| `ReadViews.cs` | 115 | file 6·- | 9 |
| `Remote.cs` | 501 | file 7·-; clock 7·-; net 14·-; env 3·- | 5 |
| `Repo.cs` | 269 | file 17·-; git 14·H; gh 1·- | 3 |
| `Reports.cs` | 511 | file 27·-; clock 2·-; env 1·- | 19 |
| `RunningAgents.cs` | 256 | file 9·-; clock 2·- | 5 |
| `SessionCarry.cs` | 287 | file 20·-; env 2·- | 6 |
| `SettingsRepo.cs` | 218 | file 17·-; clock 1·-; git 14·H; gh 5·- | 10 |
| `SettingsSync.cs` | 137 | file 1·-; git 6·H | 9 |
| `SharedConsole.cs` | 98 | proc 4·-; clock 2·-; env 2·- | 1 |
| `SharedSettings.cs` | 135 | file 1·- | 8 |
| `Shells.cs` | 122 | proc 3·-; file 5·-; env 5·-; git 1·- | 3 |
| `SpareSession.cs` | 83 | file 2·-; claude 1·E | 5 |
| `Stalls.cs` | 397 | clock 5·- | 8 |
| `StartFailure.cs` | 26 | git 1·- | 0 |
| `Stories.cs` | 96 | clock 1·- | 4 |
| `StoryBoards.cs` | 378 | file 19·-; claude 1·E | 6 |
| `StreamInbox.cs` | 89 | clock 3·-; ui 1·- | 1 |
| `SyncConflicts.cs` | 360 | file 18·-; clock 1·- | 8 |
| `SyncedFolder.cs` | 311 | file 34·-; clock 1·-; watch 2·- | 10 |
| `SyncedProjects.cs` | 268 | file 8·-; clock 1·- | 8 |
| `SyncHistory.cs` | 155 | file 5·- | 7 |
| `SyncLock.cs` | 159 | proc 2·-; file 12·-; clock 5·- | 1 |
| `SyncNow.cs` | 97 | file 2·-; git 2·H | 13 |
| `SyncRound.cs` | 920 | proc 3·H; file 18·-; clock 9·-; git 38·H | 28 |
| `SyncState.cs` | 58 | clock 1·- | 2 |
| `Themes.cs` | 178 | file 4·- | 7 |
| `TicketTitle.cs` | 77 | claude 1·E | 3 |
| `TokenUse.cs` | 374 | file 10·-; clock 2·- | 12 |
| `Tools.cs` | 199 | proc 5·-; file 1·-; net 9·-; env 4·- | 4 |
| `Updater.cs` | 227 | proc 9·-; file 20·-; env 7·- | 6 |
| `UsageMeter.cs` | 154 | file 5·-; clock 1·- | 5 |
| `UserHome.cs` | 25 | env 2·- | 0 |
| `WorkTimer.cs` | 178 | file 6·- | 2 |

Files with none of these: 42 of 156.



## Per file: Darg.Desktop

| File | lines | outside calls (kind count·status) | other features used |
|---|---:|---|---:|
| `ViewModels/AgentsViewModel.cs` | 3523 | proc 4·H; file 30·H; clock 27·H; git 2·-; claude 2·E; watch 2·-; ui 16·- | 88 |
| `ViewModels/AgentsViewModel.WasRunning.cs` | 153 | clock 1·- | 8 |
| `ViewModels/AgentsViewModel.Worktrees.cs` | 29 | file 1·- | 6 |
| `ViewModels/AgentViewModel.Machine.cs` | 132 | clock 1·- | 4 |
| `ViewModels/ArtifactsViewModel.cs` | 178 | proc 3·-; file 1·-; clock 4·-; watch 2·-; ui 2·- | 6 |
| `ViewModels/AutoSync.cs` | 457 | proc 3·-; file 1·-; clock 15·-; env 1·-; git 2·-; watch 2·-; ui 5·- | 16 |
| `ViewModels/BoardViewModel.Archive.cs` | 155 | file 1·-; clock 2·-; watch 2·-; ui 2·- | 8 |
| `ViewModels/BoardViewModel.Blockers.cs` | 266 | file 1·-; clock 2·-; ui 1·- | 10 |
| `ViewModels/BoardViewModel.cs` | 2706 | file 16·-; clock 9·-; watch 4·-; ui 7·- | 47 |
| `ViewModels/BoardViewModel.Reading.cs` | 163 | clock 1·-; ui 4·- | 9 |
| `ViewModels/BoardViewModel.States.cs` | 232 | ui 2·- | 12 |
| `ViewModels/BoardViewModel.Waits.cs` | 151 | file 1·-; clock 5·-; ui 2·- | 7 |
| `ViewModels/CardViewModel.Detail.cs` | 37 | clock 1·- | 3 |
| `ViewModels/CodeViewModel.cs` | 241 | file 3·-; clock 1·-; git 3·-; ui 1·- | 7 |
| `ViewModels/ConsolesViewModel.cs` | 162 | ui 2·- | 4 |
| `ViewModels/ContextViewModel.cs` | 120 | proc 2·- | 6 |
| `ViewModels/DesignViewModel.cs` | 1211 | proc 2·-; file 6·-; clock 1·-; env 1·-; ui 5·- | 29 |
| `ViewModels/DocsViewModel.cs` | 276 | proc 2·-; file 8·-; clock 3·-; watch 2·-; ui 2·- | 6 |
| `ViewModels/GitHubViewModel.cs` | 492 | proc 2·-; file 1·-; clock 2·-; git 3·-; ui 2·- | 16 |
| `ViewModels/HomeViewModel.cs` | 231 | proc 2·-; file 2·-; clock 4·-; git 2·-; ui 1·- | 10 |
| `ViewModels/LeavingCheckViewModel.cs` | 220 | clock 3·- | 15 |
| `ViewModels/MainViewModel.Api.cs` | 914 | file 2·-; clock 1·-; git 2·-; ui 11·- | 46 |
| `ViewModels/MainViewModel.AutoSync.cs` | 140 | file 2·-; clock 1·-; ui 2·- | 14 |
| `ViewModels/MainViewModel.Cards.cs` | 218 | file 1·-; clock 2·-; ui 3·- | 13 |
| `ViewModels/MainViewModel.cs` | 1495 | file 9·-; clock 10·-; env 5·-; ui 45·- | 79 |
| `ViewModels/MainViewModel.Leaving.cs` | 100 | ui 3·- | 17 |
| `ViewModels/MainViewModel.Nav.cs` | 123 | clock 1·-; ui 2·- | 13 |
| `ViewModels/MainViewModel.NeedsYou.cs` | 119 | file 1·-; ui 7·- | 12 |
| `ViewModels/MainViewModel.Phone.cs` | 70 | ui 3·- | 6 |
| `ViewModels/MainViewModel.ProjectFile.cs` | 166 | file 8·-; clock 5·-; watch 2·-; ui 4·- | 7 |
| `ViewModels/MainViewModel.Push.cs` | 134 | file 1·-; clock 2·-; ui 4·- | 9 |
| `ViewModels/MainViewModel.Queues.cs` | 124 | ui 3·- | 6 |
| `ViewModels/MainViewModel.SettingsSync.cs` | 49 | git 1·- | 9 |
| `ViewModels/MainViewModel.Sync.cs` | 304 | ui 9·- | 21 |
| `ViewModels/MainViewModel.Synced.cs` | 136 | ui 4·- | 10 |
| `ViewModels/MascotViewModel.cs` | 752 | file 14·-; clock 9·-; watch 2·-; ui 5·- | 37 |
| `ViewModels/MistakesViewModel.cs` | 119 | proc 2·-; file 2·-; clock 2·-; watch 2·-; ui 2·- | 6 |
| `ViewModels/NotesViewModel.cs` | 645 | file 4·-; clock 4·-; watch 4·-; ui 3·- | 14 |
| `ViewModels/PhoneViewModel.cs` | 180 | clock 3·-; env 1·H; ui 2·- | 8 |
| `ViewModels/PictureAttachments.cs` | 95 | file 1·- | 3 |
| `ViewModels/PluginSection.cs` | 54 | proc 4·-; clock 1·- | 4 |
| `ViewModels/PreviewViewModel.cs` | 108 | proc 2·-; clock 2·-; ui 5·- | 2 |
| `ViewModels/ProjectViewModel.Plans.cs` | 58 | file 2·- | 8 |
| `ViewModels/ProjectViewModel.Sync.cs` | 66 | ui 2·- | 7 |
| `ViewModels/QueuesViewModel.cs` | 716 | file 1·-; clock 4·-; claude 1·E; ui 6·- | 19 |
| `ViewModels/ReportsViewModel.cs` | 398 | proc 2·-; file 2·-; clock 4·-; env 1·-; watch 2·-; ui 2·- | 13 |
| `ViewModels/RestartViewModel.cs` | 322 | file 3·H; clock 5·-; ui 4·- | 11 |
| `ViewModels/SettingsViewModel.cs` | 275 | clock 1·-; git 6·-; ui 4·- | 15 |
| `ViewModels/SetupViewModel.cs` | 492 | gh 2·- | 23 |
| `ViewModels/SyncLineViewModel.cs` | 116 | clock 3·-; ui 1·- | 6 |
| `ViewModels/SyncViewModel.cs` | 256 | file 2·-; clock 3·-; ui 2·- | 16 |
| `ViewModels/TokenBreakdownViewModel.cs` | 180 | clock 1·-; ui 2·- | 6 |
| `ViewModels/ToolsViewModel.cs` | 150 | proc 2·-; file 2·-; clock 3·-; git 1·- | 8 |
| `ViewModels/UsageViewModel.cs` | 139 | clock 4·-; ui 3·- | 12 |
| `ViewModels/WorktreeTending.cs` | 200 | clock 7·-; ui 3·- | 6 |
| `Views/Beat.cs` | 44 | clock 4·-; ui 1·- | 1 |
| `Views/BoardView.axaml.cs` | 240 | ui 3·- | 11 |
| `Views/ConsolesView.axaml.cs` | 99 | proc 1·-; ui 6·- | 2 |
| `Views/DesignView.axaml.cs` | 51 | ui 2·- | 3 |
| `Views/Dictation.cs` | 300 | file 5·I; clock 6·I; net 1·-; env 1·-; ui 5·- | 5 |
| `Views/MarkdownView.cs` | 379 | proc 4·-; file 3·-; clock 2·-; ui 1·- | 10 |
| `Views/MiddleScroll.cs` | 193 | clock 3·-; ui 2·- | 3 |
| `Views/NotesView.axaml.cs` | 90 | ui 2·- | 4 |
| `Views/SetupView.axaml.cs` | 31 | file 1·- | 1 |
| `Views/StickToBottom.cs` | 110 | ui 3·- | 4 |
| `Views/TranscriptFind.cs` | 161 | ui 4·- | 6 |
| `Views/TranscriptPanel.cs` | 498 | clock 2·-; ui 3·- | 3 |
| `Views/UserJumps.cs` | 115 | ui 3·- | 3 |
| `App.axaml.cs` | 62 | file 1·-; clock 4·-; env 2·-; ui 4·- | 10 |
| `CloseWitness.cs` | 39 | proc 1·-; env 2·- | 0 |
| `MainWindow.axaml.cs` | 267 | ui 5·- | 17 |
| `Program.cs` | 65 | proc 1·-; file 3·-; clock 2·-; env 1·- | 8 |
| `UiStacks.cs` | 72 | clock 2·-; env 2·- | 4 |

Files with none of these: 40 of 113.



Views and App files that only draw, bind or handle input are not in the table (no outside call matched). The 244 UI-dispatcher hits sit mostly in `MainViewModel` (45), `AgentsViewModel` (16), `MainViewModel.Api` (11), `MainViewModel.Sync` (9) and the views' code-behind; none has a seam.

## Per test class

### Test flags

`git` real git repos or the `TwoMachines` / `FastGit` helpers; `gh` fake gh or `GitHub`; `fakeclaude` the python fake claude, `HoldTurns` or a `FAKE_*` variable; `files` real temp folders; `process` starts or inspects processes; `network` local servers or clients; `clock` sleeps, delays, stopwatches or `Until` polling; `watcher` file watchers. Totals: git 66 files (Core 41 files / 319 tests, Desktop 25 / 69), fakeclaude 100 (Core 2 / 19, Desktop 98 / 335), gh 7 (29 tests), network 13 (67), process 29 (147), watcher 9 (53), files 265, clock 181. A test using only `DargApp` also makes a git repo through `DargApp.TemplateRepo`, which the git flag does not show. Core has 22 files (130 tests) that touch no outside system at all, and 71 files (577 tests) that touch only real temp files.

### Darg.Core.Tests

| File (classes) | tests | owns | also uses | static hooks |
|---|---:|---|---|---|
| `AgentCapTests` + DiskSpaceTests, MemoryChargeTests, InstanceCapTests | 11 | AgentCap | files | DiskSpace.Reader |
| `AgentLinksTests`  | 5 | AgentLinks |  |  |
| `AgentPicturesTests`  | 5 | AgentPictures | git, files |  |
| `AgentShellTests`  | 2 | AgentShell |  |  |
| `AgentStoreStarvedPoolTests` + AgentStoreStarvedPoolAlone | 1 | AgentStore | files |  |
| `AgentStoreTests` + AgentStoreHooks | 20 | AgentStore | files, clock |  |
| `AgentTests` + StreamParserTests, LiveAgentTests | 16 | StreamParser | git, files |  |
| `AgentTimingsTests`  | 8 | AgentTimings | git, clock |  |
| `AgentWorktreesTests`  | 17 | AgentWorktrees | git, files, clock |  |
| `ArchivedBoardsTests`  | 4 | ArchivedBoards | files |  |
| `ArtifactTests`  | 12 | Artifact | files, network |  |
| `AttentionColumnTests`  | 3 | AttentionColumn | files |  |
| `BlockedStartTests`  | 5 | BlockedStart |  |  |
| `BlockersTests`  | 5 | Blockers | files |  |
| `BoardJsonMergeTests`  | 17 | BoardJsonMerge | files |  |
| `BoardLayoutTests`  | 5 | BoardLayout | files |  |
| `BoardSyncTests`  | 15 | BoardSync | git, files | BeforeMerge |
| `BoardTests`  | 15 | BoardStore (card files) | files, clock |  |
| `BoundedGit`  | helper | Start | git, process |  |
| `BoundedGitTests`  | 3 | GitRunner (time limits) | files, process, clock |  |
| `BuildNodeReuseTests`  | 2 | AgentSession (child env) | process |  |
| `BulkStartTests`  | 9 | BulkStart |  |  |
| `BurstWriterPoolTests` + FullPool | 2 | BurstWriter | files, clock |  |
| `CardBranchTests`  | 5 | CardBranch |  |  |
| `CardDecisionTests`  | 11 | CardDecision | files |  |
| `CardFileCacheTests`  | 5 | CardFileCache | files, watcher |  |
| `CardImproverTests`  | 3 | CardImprover | files |  |
| `CardIndexTests`  | 3 | CardIndex | files |  |
| `CardLinksTests`  | 6 | CardLinks | files |  |
| `CardOrderTests`  | 11 | BoardStore (card order) | files |  |
| `CardQueueTests` + World, QueueWithCoreTests | 34 | CardQueue | files |  |
| `CardRankTests`  | 6 | CardRank |  |  |
| `CardRenumberTests`  | 6 | CardRenumber | git, files, watcher |  |
| `CardStatesTests`  | 5 | CardStates | files |  |
| `CardTravelTests`  | 11 | CardTravel | git, files |  |
| `CardWaitTests`  | 11 | CardWait | git, files, clock |  |
| `CardWorktreeTests`  | 10 | CardWorktree | git, files | UseGit |
| `ChatTitleTests`  | 3 | ChatTitle |  |  |
| `ChildProcessesTests`  | 10 | ChildProcesses | files, process, clock | LeftBehind |
| `ClaudeDrawTests`  | 4 | ClaudeDraw |  |  |
| `ColumnSortTests`  | 8 | ColumnSort | files, watcher |  |
| `ColumnWidthsTests`  | 5 | ColumnWidths | files |  |
| `CommitsTests`  | 12 | Commits | git, files |  |
| `ContextFilesTests`  | 2 | ContextFiles | files |  |
| `ConversationSyncTests`  | 5 | SyncRound (conversation hold) | git, files |  |
| `CopiesTests`  | 4 | Copies | files |  |
| `CutOffTurnTests`  | 2 | CutOffTurn | files |  |
| `DargBranchTests`  | 15 | DargBranch | git, files, process, clock |  |
| `DargCheckoutTests`  | 5 | SyncRound/DargBranch (checkout guard) | git, files |  |
| `DargRemoteTests`  | 16 | DargRemote | git, gh, fakeclaude, files | UseGh |
| `DargStaysOffCodeBranchesTests`  | 2 | DargBranch (repo hygiene) | git, files |  |
| `DargSyncTests`  | 12 | DargSync | git, files |  |
| `DecisionReportTests`  | 10 | DecisionReport | git, files |  |
| `DecisionsTests`  | 4 | Decisions | files |  |
| `DefaultContextTests`  | 2 | DefaultContext | files |  |
| `DefaultModelKeptTests`  | 2 | AgentChoices | files, clock |  |
| `DocLinksTests` + CrossFolderDocLinksTests | 17 | DocLinks | files |  |
| `DocsTests`  | 9 | docs/ consistency | files |  |
| `ExitLogTests`  | 5 | ExitLog | files |  |
| `FakeNtfy`  | helper | Start | network |  |
| `FastGit`  | helper | GitRunner | git, files |  |
| `FavourSonnetTests`  | 10 | ModelProfiles | files |  |
| `FettleRulesTests` + LiveFettleRulesTests, SendBack | 6 | FettleRules | files |  |
| `FlowTests` + ProjectFlowTests, FlowGeneratorTests | 14 | FlowStore | files |  |
| `GitHubDetailTests`  | 10 | GitHubDetail |  |  |
| `GitHubTests`  | 8 | GitHub | files |  |
| `HeldFileTests`  | 5 | HeldFile | files, clock |  |
| `IdleCloseSettingTests`  | 3 | IdleClose | files |  |
| `ImagePathsTests`  | 3 | ImagePaths | files |  |
| `InstalledRebuildTests`  | 10 | InstalledRebuild | files |  |
| `InstanceTests`  | 13 | InstanceConfig | files, clock |  |
| `LabelFilterTests`  | 1 | LabelFilter |  |  |
| `LastProjectTests` + LastOpenTests | 6 | LastProject | files, clock |  |
| `LeavingCheckTests`  | 20 | LeavingCheck | git, files |  |
| `LeavingDargTests`  | 13 | LeavingDarg | git, files, clock |  |
| `LeavingPushTests`  | 10 | LeavingCheck | git, files, process, clock |  |
| `LeavingWaitTests`  | 7 | LeavingWait |  |  |
| `LiveCopyTests`  | 3 | LiveCopy | git, files |  |
| `LogKeepTests`  | 4 | LogKeep | files, process |  |
| `MachineTests`  | 6 | Machines | files |  |
| `MarkdownTests`  | 7 | Markdown |  |  |
| `McpServersTests`  | 9 | McpServers | files, watcher |  |
| `MessageImagesTests`  | 3 | MessageImages | files |  |
| `MigrationTests`  | 4 | InstanceConfig | files |  |
| `MineCopyTests`  | 9 | MineCopy | files |  |
| `MissingReposTests`  | 6 | MissingRepos | git, files |  |
| `MistakeLogTests`  | 6 | MistakeLog | files |  |
| `ModelProfilesTests`  | 18 | ModelProfiles | window, files |  |
| `NavHistoryTests`  | 5 | NavHistory |  |  |
| `NeedsYouTests`  | 4 | NeedsYouItem |  |  |
| `NewBoardTests`  | 7 | BoardStore | files |  |
| `NewInAttentionTests`  | 4 | NewInAttention | files |  |
| `NextIdTests`  | 12 | BoardStore | files |  |
| `NoHardcodedInstallTests`  | 1 | source scan | files |  |
| `NotesTests` + CreateCardTests, NoteStoreTests, WallColumnTests, PictureTests | 34 | Note | files |  |
| `PathTokensTests`  | 14 | PathTokens | files |  |
| `PerfTests`  | 4 | Watch | files, clock, watcher | LogFile |
| `PhoneFettleTests`  | 4 | PhoneFettle |  |  |
| `PipeThreadTests` + PipeThreadsAlone | 3 | Pipes | fakeclaude, files, process, clock |  |
| `PlanCommitsTests`  | 8 | PlanCommits | git, files | StandIn |
| `PlanListKeptTests`  | 2 | PlanStore | files |  |
| `PlanMakingTests`  | 7 | PlanMaking | files |  |
| `PlannerTests`  | 15 | Planner | files |  |
| `PlansTests`  | 22 | PlanStore | files |  |
| `PluginsTests`  | 5 | PluginStore | files, network, clock |  |
| `PreviewTests` + DevServerTests | 5 | Preview | files, process, clock |  |
| `ProcessIoTests`  | 5 | ProcessIo | git, files, process, clock, watcher | LogFile |
| `Program`  | helper | Program | files, process, clock |  |
| `ProjectBoardsTests`  | 2 | ProjectBoards | files |  |
| `ProjectDataTests`  | 17 | ProjectData | files, clock |  |
| `ProjectDetectTests`  | 11 | ProjectDetect | files |  |
| `ProjectFileTests`  | 6 | ProjectFile | files |  |
| `ProjectFileWatchTests`  | 7 | ProjectFileWatch | files |  |
| `ProjectHomeTests`  | 7 | ProjectHome | git, files |  |
| `PushTests`  | 11 | PushStore | files, network |  |
| `QrCodeTests`  | 2 | QrCode | files, process |  |
| `ReadViewsTests`  | 6 | ReadViews | files |  |
| `RemoteAgentsTests` + FakeDesktop | 4 | RemoteAgent |  |  |
| `RemoteTests`  | 9 | RemoteServer | files, network |  |
| `RenameFolderTests`  | 1 | tools/rename-folder.ps1 | git, files, process |  |
| `RepoGitDiesTests`  | 4 | Repo/GitRunner (git dies) | git, files | UseGit |
| `RepoGitHeldTests`  | 5 | Repo/GitRunner (git held) | git, files | UseGit |
| `ReportArchiveTests`  | 2 | ReportArchive | files |  |
| `ReportCacheTests`  | 4 | ReportCache | files |  |
| `ReportFlowTests`  | 7 | ReportFlow | files |  |
| `ReportStoreTests`  | 19 | ReportStore | files |  |
| `ReposTests`  | 6 | ProjectConfig repos | files |  |
| `RepoTests`  | 5 | Repo | git, files |  |
| `ResumeFallbackTests`  | 14 | ResumeFallback |  |  |
| `RunningAgentsTests`  | 12 | RunningAgents | files, clock |  |
| `SameIdTests`  | 3 | SameId | files |  |
| `SavedCommandTests`  | 3 | SavedCommand | files |  |
| `SessionCarryTests`  | 10 | SessionCarry | files, process |  |
| `SettingsSyncTests`  | 5 | SettingsSync | git |  |
| `SharedConsoleTests`  | 2 | SharedConsole | git, files, process, clock |  |
| `SharedSettingsTests`  | 8 | SharedSettings | files |  |
| `ShellsTests`  | 5 | Shells |  |  |
| `SpareSessionTests`  | 2 | SpareSession | files |  |
| `SpeechTests`  | 6 | SpeechSegmenter |  |  |
| `StallNoStackTests`  | 11 | StallWatch | files, clock, watcher | LogFile |
| `StallTests` + Item | 7 | StallWatch | files, process, clock | LogFile |
| `StartFailureTests`  | 2 | StartFailure | git |  |
| `StoreCacheTests`  | 4 | StoreCache | files |  |
| `StoreFollowTests`  | 5 | StoreFollow | files |  |
| `StoriesTests`  | 6 | Stories |  |  |
| `StoryBoardsTests`  | 21 | StoryBoards | files |  |
| `StoryCardsTests`  | 4 | StoryCards |  |  |
| `StreamingTests` + Ui | 7 | AssistantDelta | clock |  |
| `SyncConflictsTests`  | 17 | SyncConflicts | files |  |
| `SyncedFolderTests`  | 6 | SyncedFolder | files |  |
| `SyncedProjectsTests`  | 7 | SyncedProjects | git, files |  |
| `SyncedWatchTests`  | 3 | SyncedWatch | files, clock, watcher |  |
| `SyncPanelCoreTests`  | 10 | SyncHistory | files |  |
| `SyncRoundGitCountTests` + RefFilesTests | 7 | SyncRound | git, files |  |
| `SyncRoundGitDiesTests`  | 6 | SyncRound | git, files | UseGit |
| `SyncRoundGitLocksTests`  | 4 | SyncRound | git, files | UseGit |
| `SyncRoundTests` + SyncTestBase, SyncRoundMergeTests, SyncRoundRemoteTests, SyncLockTests, OtherCopy, SyncWordsTests | 20 | SyncRound | git, files, process, clock | BeforeMerge |
| `TestGitTests`  | 3 | FastGit test helper | git, files |  |
| `TestScriptGivesUpTests`  | 11 | tools/test.ps1 | files, process, clock |  |
| `ThemesTests`  | 3 | Themes | files |  |
| `TicketQualityTests`  | 14 | TicketQuality |  |  |
| `TicketTitleTests`  | 6 | TicketTitle | files |  |
| `TokenSaverTests`  | 5 | TokenSaver | files |  |
| `TokenUseTests`  | 20 | TokenUse ledger | files |  |
| `ToolsTests`  | 5 | Tools | clock |  |
| `TwoMachines` + Side | helper | Repo | git, files |  |
| `UiIoTests` + UiIoAlone | 7 | UiIo | files, clock |  |
| `UpdaterTests`  | 6 | Updater | files, process, clock |  |
| `UsageLimitTests`  | 15 | UsageLimit | files |  |
| `UsageMeterTests`  | 13 | UsageMeter | files, clock |  |
| `WorkTimerTests`  | 10 | WorkTimer | files |  |

### Darg.Desktop.Tests

| File (classes) | tests | owns | also uses | static hooks |
|---|---:|---|---|---|
| `AddFolderTests`  | 1 | ProjectData | files |  |
| `AgentAskTests`  | 2 | AgentViewModel (asks) | fakeclaude, clock |  |
| `AgentBoardTabsTests`  | 3 | AgentBoardTab | fakeclaude |  |
| `AgentBurstTests`  | 2 | AgentViewModel (event bursts) | fakeclaude, clock | HoldTurns |
| `AgentCapTests` + DiskHoldTests, MemoryHoldTests | 9 | AgentCap | fakeclaude, files, clock | DiskPaths,DiskSpace.Reader,HoldTurns,MemoryCharge.Reader |
| `AgentCleanupTests`  | 1 | AgentSession (leftovers) | fakeclaude, files, process, clock | LeftBehind |
| `AgentLinkTests`  | 2 | MainViewModel nav (agent links) |  |  |
| `AgentPicturesInTests`  | 3 | AgentPictures | fakeclaude, files, clock |  |
| `AgentPicturesTests`  | 1 | AgentPictures | fakeclaude, files, clock |  |
| `AgentsFollowDiskTests`  | 4 | AgentStore | fakeclaude, files, clock |  |
| `AgentShellTests`  | 2 | AgentShell | fakeclaude, files, clock |  |
| `AgentsInDargTests`  | 2 | AgentStore | fakeclaude, files, clock |  |
| `AgentsNeedsYouFilterTests`  | 1 | AgentsViewModel (filter) | fakeclaude, clock | HoldTurns |
| `AgentTimingsTests`  | 2 | AgentTimings | files, process, clock |  |
| `AllBoardTests`  | 7 | BoardStore | fakeclaude, files, clock |  |
| `AnswerStaysTests`  | 3 | Transcript (scroll) | fakeclaude, clock |  |
| `ArchivedBoardsTests`  | 2 | ArchivedBoards | files, clock |  |
| `AutoContinueTests`  | 2 | AgentViewModel | fakeclaude, files, clock | ResetClock |
| `AutoSyncCardTests`  | 11 | AutoSync | files, clock |  |
| `AutoSyncSkipTests`  | 3 | AutoSync | git |  |
| `AutoSyncTests` + Setup | 10 | AutoSync | git, files, clock |  |
| `AwayRecapTests`  | 3 | AwayRecap | clock |  |
| `BlockedByTests` + BoardReads | 7 | BoardViewModel (blockers) | files, clock |  |
| `BlockedStartTests`  | 4 | BlockedStart | fakeclaude, files, clock |  |
| `BoardReloadTests`  | 3 | BoardViewModel (reads) | clock |  |
| `BoardRowsTests`  | 1 | BoardViewModel (rows) | clock |  |
| `BoardSwitchTests`  | 1 | BoardViewModel (switch) | files, clock |  |
| `BoardTabsTests`  | 7 | BoardTab | fakeclaude, files, clock |  |
| `BulkStartTests`  | 6 | BulkStart | fakeclaude, files, clock | HoldTurns |
| `CardBranchTravelTests`  | 2 | CardBranch | git, fakeclaude, files, clock | HoldTurns |
| `CardHeaderTests`  | 1 | CardViewModel |  |  |
| `CardLinkTests`  | 2 | CardLinks | fakeclaude, files, clock |  |
| `CardMenuTests`  | 2 | CardViewModel (menu) | files, clock |  |
| `CardRankTests`  | 2 | CardRank | files, clock |  |
| `CardReadTests`  | 2 | CardIndex/ReadViews | fakeclaude, files |  |
| `CardsOffUiTests` + SlowBoards | 1 | API cards (off UI thread) | fakeclaude, clock |  |
| `CardWaitTests`  | 4 | CardWait | fakeclaude, files, clock | HoldTurns |
| `CardWorkTests`  | 9 | BoardViewModel (work on card) | fakeclaude, files, clock | HoldTurns |
| `CardWorktreeCleanupTests`  | 3 | CardWorktree | files, clock |  |
| `CloneMissingRepoTests`  | 1 | Setup (clone repo) | git, files |  |
| `CloneOtherMachineTests`  | 1 | SyncedRepo | git, gh, fakeclaude, files |  |
| `ClosedProjectTests`  | 1 | ProjectViewModel (closed) | fakeclaude, clock |  |
| `ColumnSortTests`  | 4 | BoardViewModel (sort) | files, clock |  |
| `ColumnWidthTests`  | 1 | ColumnWidths |  |  |
| `ContextPageTests`  | 1 | ContextViewModel | files, clock |  |
| `CutOffAgentTests`  | 5 | AgentStore | fakeclaude, files, clock |  |
| `DargApp` + TurnHold | helper | Repo | git, fakeclaude, files, clock | HoldTurns |
| `DargFolderTests`  | 2 | ProjectData (.darg folder) | files, clock |  |
| `DecisionTests`  | 23 | CardDecision | fakeclaude, files, clock | HoldTurns |
| `DefaultFlowTests`  | 4 | FlowStore | fakeclaude, clock |  |
| `DesignPageTests`  | 10 | Node | fakeclaude, files, clock |  |
| `DictationTests` + WaveSource | 3 | Dictation | files, clock | SourceFactory |
| `DiedOnStartTests`  | 2 | AgentStore | fakeclaude, files, clock |  |
| `DocLinkTests`  | 10 | DocLink | files, clock |  |
| `DoneCardTests`  | 6 | ReportStore/agents (done card) | fakeclaude, files, clock | HoldTurns |
| `EnterSendsTests`  | 3 | EnterSends | fakeclaude, clock |  |
| `ExitLogTests`  | 2 | ExitLog | files |  |
| `FakeStartWaitTests`  | 1 | test harness (fake start) | fakeclaude, clock |  |
| `FavourSonnetTests`  | 2 | ModelProfiles | fakeclaude, files, clock |  |
| `FettleChatTests`  | 8 | FettleChat | fakeclaude, files, clock | HoldTurns |
| `FettlePicturesTests`  | 2 | Pictures | fakeclaude, files, clock |  |
| `FettleSaveOffDiskTests`  | 1 | AgentStore | files |  |
| `FettleScreenshotTests`  | 1 | Mascot (Fettle) screenshot | files |  |
| `FettleSpareTests`  | 5 | SpareSession | fakeclaude, files, process, clock |  |
| `FettleTabTests`  | 2 | NotificationEntry |  |  |
| `FollowUpCardTests`  | 3 | FollowUpCards | fakeclaude, clock |  |
| `GitHubPageTests`  | 6 | GitHub | git, gh, fakeclaude, files, clock |  |
| `GitSafetyBriefingTests`  | 2 | FettleRules briefing | fakeclaude, files, clock |  |
| `GoToBottomTests`  | 1 | GoToBottom | fakeclaude, clock |  |
| `HeaderHoverTests` + TopBarTests | 2 | header hover |  |  |
| `HomeAgentCountTests`  | 1 | HomeViewModel | fakeclaude, clock |  |
| `HomeCommitsTests`  | 1 | HomeCommit | files |  |
| `IdleAnimationTests`  | 2 | Beat | clock |  |
| `IdleCloseTests` + ContinueSavedTests | 6 | IdleClose | fakeclaude, files, process, clock | HoldTurns |
| `IdleLimitTests`  | 3 | IdleClose | fakeclaude, process, clock |  |
| `InboxStartTests`  | 2 | StoryBoards/inbox | clock |  |
| `InstanceCapTests`  | 1 | AgentCap (instance cap) | fakeclaude, files, clock | HoldTurns |
| `LabelRowTests`  | 2 | ChipRow |  |  |
| `LastOpenTests`  | 4 | LastOpen | files |  |
| `LaunchOffUiTests` + Probe | 3 | Launch | fakeclaude, clock |  |
| `LeakTests` + LeakRoots | 3 | window collectability | gh, fakeclaude, files, clock |  |
| `LeavingAgentsTests`  | 2 | LeavingAgent | git, fakeclaude, clock | HoldTurns |
| `LeavingCheckApiTests`  | 6 | LeavingCheck | git, fakeclaude, files, network, clock | HoldTurns |
| `LeavingPanelTests`  | 2 | LeavingCheck panel | git, fakeclaude, files, clock | HoldTurns |
| `LiveQaWorktreeTests`  | 3 | QaWorktrees | fakeclaude, files, process, clock | HoldTurns |
| `LongColumnDropTests`  | 1 | BoardStore | clock |  |
| `MakeAllTests`  | 3 | BoardStore | files, clock |  |
| `McpPickTests`  | 2 | McpServers | fakeclaude, files, clock |  |
| `MiddleScrollTests`  | 2 | MiddleScroll | clock |  |
| `MineCopyTests`  | 1 | MineCopy | files |  |
| `MobileAgentsTests` + Held | 2 | Reading | fakeclaude, files, clock | HoldTurns |
| `MobileFettleTests` + FakeVoice | 3 | PhoneFettle (mobile) | fakeclaude, clock |  |
| `MobileNeedsYouTests` + PhoneSteps | 2 | NeedsYou (mobile) | fakeclaude, files, clock |  |
| `MobileOfflineTests` + PcSwitch | 4 | AnswerCache (mobile) | files, network, clock |  |
| `MobileReadViewsTests` + Canned | 4 | ReadViews (mobile) | files |  |
| `MobileShellTests`  | 4 | Mobile shell |  |  |
| `NeedsYouTabsTests`  | 1 | AgentState | fakeclaude, clock |  |
| `NewAgentBoxTests`  | 1 | AgentsViewModel (new box) |  |  |
| `NewCardTests`  | 7 | CardMaking/new-card | fakeclaude, files, clock |  |
| `NewInAttentionTabsTests`  | 2 | NewInAttention | files, clock |  |
| `NotificationClickTests`  | 6 | Notification | files, clock |  |
| `OffThreadReloadTests` + Reads | 2 | NoteStore | files, clock, watcher |  |
| `OldDoneAndBoardsTests`  | 2 | BoardViewModel (old done) | files |  |
| `OptimiseTokensTests`  | 4 | TokenSaver | fakeclaude, files, clock |  |
| `OverviewTests`  | 1 | Overview | fakeclaude, files, clock |  |
| `PhoneAccessTests`  | 1 | RemoteHost | network, clock |  |
| `PhoneAgentsTests` + Phone | 2 | API agents (phone) | fakeclaude, clock | HoldTurns |
| `PhoneBoardApiTests`  | 3 | API board (phone) | fakeclaude, clock |  |
| `PhoneBoardTests`  | 6 | Mobile board | clock |  |
| `PhoneFettleTests`  | 4 | PhoneFettle | fakeclaude, clock |  |
| `PhonePairingTests`  | 6 | RemoteHost | files, network, clock |  |
| `PickCacheTests`  | 1 | PickCache | fakeclaude, files, clock | HoldTurns |
| `PickOverlapTests` + PickHold | 7 | ModelProfiles (pick) | fakeclaude, files, process, clock | HoldTurns |
| `PictureHomeKeptTests`  | 2 | PictureHome | fakeclaude, files, clock |  |
| `PlanCommitTests`  | 3 | Outcome | git, fakeclaude, files, clock |  |
| `PlannerTests`  | 5 | Planner | fakeclaude, files, clock | HoldTurns |
| `PluginSectionTests`  | 2 | PluginSection | files, network, clock |  |
| `ProfileHooksTests`  | 1 | ModelProfiles | fakeclaude, files, clock |  |
| `ProfileMcpTests`  | 2 | ModelProfiles | fakeclaude, files, clock |  |
| `ProfilePickTests`  | 2 | ProfilePick | fakeclaude, clock | HoldTurns |
| `ProgressWaitTests`  | 4 | test harness (progress) | clock |  |
| `ProjectFileReloadTests`  | 5 | ProjectFile | fakeclaude, files, clock | HoldTurns |
| `ProjectPlanTests`  | 1 | Features | fakeclaude, files, clock |  |
| `ProjectSettingsMoveTests`  | 1 | ProjectData.MoveSettings | files |  |
| `PushTests`  | 3 | Snapshot | files, network, clock |  |
| `QaBesideWorkTests`  | 3 | AgentsViewModel (QA beside work) | fakeclaude, clock | HoldTurns |
| `QaNotesBoxTests`  | 5 | QaNotes | files, clock |  |
| `QaWorktreeTests`  | 1 | QaWorktrees | fakeclaude, files, clock | HoldTurns |
| `QuestionPictureTests`  | 3 | QuestionItem | fakeclaude, files, clock |  |
| `QueueGhostTests`  | 1 | Queue ghosts | clock |  |
| `QueueSweepTests`  | 6 | CardQueue + flows | fakeclaude, files, clock | HoldTurns |
| `QueueTests`  | 15 | CardQueue | fakeclaude, files, clock | HoldTurns,ResetClock |
| `QueueWithTests`  | 2 | QueueWith | fakeclaude, files, clock |  |
| `ReadViewsApiTests`  | 1 | ReadViews | files |  |
| `RenumberFollowTests`  | 1 | CardRenumber | fakeclaude, files, clock | HoldTurns |
| `RenumberSyncTests`  | 1 | CardRenumber (sync) | git, fakeclaude, files, clock | HoldTurns |
| `ReplacedAgentTests`  | 10 | AgentsViewModel (replaced) | fakeclaude, files, clock | HoldTurns |
| `ReportReadingTests` + Opens, UiHold | 2 | ReportsViewModel | fakeclaude, files, process, clock |  |
| `RestartHeaderTests`  | 5 | RestartViewModel | files |  |
| `ResumeFallbackTests`  | 5 | ResumeFallback | fakeclaude, files, clock |  |
| `RightDragScrollTests`  | 6 | RightDragScroll | clock |  |
| `RunningOnTests`  | 5 | AgentStore | fakeclaude, files, network, clock | HoldTurns |
| `RunningPipTests`  | 1 | CardViewModel (running pip) | fakeclaude, clock |  |
| `SameIdTests`  | 2 | SameId | files, clock |  |
| `Sandbox`  | helper | Root | git, gh, fakeclaude, files, process, clock | DiskSpace.Reader,LogFile,MemoryCharge.Reader |
| `SandboxTests`  | 6 | PerfLog | git, clock | LogFile |
| `SavedCommandOsTests`  | 1 | SavedCommand | files |  |
| `SecondMachineTests`  | 1 | ProjectFile (second machine) | files, clock |  |
| `SendBackReasonTests`  | 7 | QaNotes/send back | files, clock |  |
| `SessionCarryTests`  | 2 | SessionCarry | fakeclaude, files, clock |  |
| `SettingsRepoTests`  | 2 | SettingsRepo | git, gh, fakeclaude, files | StandIn |
| `SettingsSyncAppTests`  | 1 | SettingsSync | git, gh, fakeclaude, files, clock |  |
| `SetupSplitTests`  | 4 | Place | files, shell open (`FakeShellOpen`) |
| `SmokeTests`  | 2 | MainWindow smoke |  |  |
| `StallStackTests`  | 1 | StallWatch/UiStacks | files, clock | LogFile |
| `StoryCardsTests`  | 1 | StoryCards |  |  |
| `StreamingReplyTests`  | 2 | AgentStore | fakeclaude, files, clock |  |
| `SyncApiTests`  | 4 | API sync | git, files, clock |  |
| `SyncedLiveTests`  | 3 | SyncedWatch | files, network, clock |  |
| `SyncedProjectsAppTests`  | 1 | SyncedProjects | git, files, clock |  |
| `SyncedSettingsTests`  | 2 | AgentsViewModel | files, shell open (`FakeShellOpen`) | |
| `SyncLineTests`  | 8 | SyncLine | git, files, clock |  |
| `SyncNowTests`  | 4 | SyncNow | git, fakeclaude, files, clock | HoldTurns |
| `SyncPanelTests`  | 2 | Sync panel | git, files, clock |  |
| `SyncRoundAppTests`  | 1 | SyncRound | git, clock |  |
| `TerminalReadTests` + BarePromptTests | 2 | GitHub | clock |  |
| `TestApp` + ResetFakeTurnsAttribute | helper | App | fakeclaude |  |
| `TestProfile` + Done | helper | Wait | git, files, clock |  |
| `TicketQualityTests`  | 3 | TicketQuality | fakeclaude, files, clock |  |
| `TileWidthTests`  | 2 | CardViewModel | clock |  |
| `TitleBarTests`  | 2 | MainWindow title bar |  |  |
| `TokenBreakdownTests`  | 2 | TokenBreakdown | fakeclaude, files, process, clock |  |
| `TranscriptSearchTests`  | 2 | TranscriptSearch | clock |  |
| `TranscriptTests`  | 4 | Transcript | clock |  |
| `TwoMachinesTests` + RefuseMissing | 2 | AgentStore | git, fakeclaude, files, clock | HoldTurns |
| `TwoMachineSyncTests`  | 1 | DargBranch sync (two machines) | git, files, clock |  |
| `UiStacksTests`  | 1 | UiStacks |  |  |
| `UserJumpsTests`  | 1 | UserJumps | clock |  |
| `WasRunningTests`  | 5 | Entry | fakeclaude, files, clock | HoldTurns |
| `WhereTests`  | 1 | BoardViewModel (where) |  |  |
| `WorkOnBatchTests`  | 3 | BoardViewModel (batch work) | fakeclaude, files, clock |  |
| `WorktreeCleanupTests`  | 1 | WorktreeTending | files, clock |  |




## Behaviours tested in more than one class

Each row: the behaviour, where it is tested, and the class that should own it. "Owner" means the one place that keeps the full test; the others keep at most one wiring test, or go.

| # | Behaviour | Tested in | Owner |
|---|---|---|---|
| 1 | A git that never ran (exit outside 0 to 255, nothing said) is run again, and a second death names the step | `RepoGitDiesTests` (4), `RepoGitHeldTests` (4 of 5), `SyncRoundGitDiesTests` (4), `PlanCommitsTests` (2), `SettingsRepoTests` (1, Desktop), `StartFailureTests` (2) | one `GitRunner` test class once the four retry copies are one |
| 2 | A git held past its time is ended and tried once more | `RepoGitHeldTests`, `BoundedGitTests`, `SyncRoundGitLocksTests` (take the lock files with it) | `BoundedGitTests` for the runner; `SyncRoundGitLocksTests` for lock cleanup only |
| 3 | A new agent waits at the cap, in order, and Start now / lifting the cap starts it | `AgentCapTests` Core ("A_new_agent_waits_once_the_cap_is_reached…") and Desktop ("Past_the_cap_new_agents_wait_and_start_in_order…", "Taking_the_cap_off…") | Core `AgentCapTests` for the rule; Desktop keeps one wiring test |
| 4 | Hold while the drive is full or memory is high, release when it clears | Core `AgentCapTests` (`DiskSpaceTests`, `MemoryChargeTests`), Desktop `AgentCapTests` (`DiskHoldTests`, `MemoryHoldTests`) | Core classes; Desktop keeps one "the line says why" test |
| 5 | Work All starts every free card once and leaves out the blocked, busy or over-cap ones | Desktop `BulkStartTests` (3 of 6), `BlockedStartTests` ("Work_All_starts_the_free_cards…"), `AgentCapTests` ("Work_all_stops_at_the_cap…"), `WorkOnBatchTests`, `CardWorkTests`; rule also in Core `BulkStartTests`, `BlockedStartTests` | Core `BulkStartTests` and `BlockedStartTests` for selection; Desktop `BulkStartTests` for the one start |
| 6 | A setting ticked in Setup is saved in `project.json` and read back | Core `FavourSonnetTests` ("…saved_in_project_json_and_read_back"), Desktop `FavourSonnetTests`, `ProjectFileReloadTests`, `SecondMachineTests`, `ProjectSettingsMoveTests`; Core `SharedSettingsTests`, `ProjectFileTests` | Core `SharedSettingsTests`; one Desktop Setup save test |
| 7 | The star score is red for a bare card and green after Improve | Core `TicketQualityTests` ("A_bare_ticket_is_red"), Desktop `TicketQualityTests` ("A_bare_card_is_red…") | Core; Desktop keeps the drawn colour only |
| 8 | A conversation saved on one machine is brought in before a resume | Core `SessionCarryTests` (3), Desktop `SessionCarryTests`, `TwoMachinesTests` | Core `SessionCarryTests` |
| 9 | A refused resume starts fresh from the transcript | Core `ResumeFallbackTests` (11), Desktop `ResumeFallbackTests` (4), `DiedOnStartTests` (2) | Core for the parse and opening; Desktop `DiedOnStartTests` for the process dying |
| 10 | A blocked card goes to the backlog and shows why | Core `CardWaitTests` (11), Desktop `CardWaitTests` (4: API, panel, agent, sweep) | Core `CardWaitTests`; Desktop keeps the panel test |
| 11 | A card's decision is answered, settles its asker's question and moves the card | Desktop `DecisionTests` (23), `AgentAskTests`, `PushTests` ("A_decision_raised_on_the_desktop_is_answered_by_a_tap"), Core `CardDecisionTests`, `PushTests` | Core `CardDecisionTests` for text and answer; Desktop `DecisionTests` for the settle and move. Five `DecisionTests` (wrapping label, picture, full-size picture, lowercase heading, fallback) need no agent |
| 12 | A cut-off agent resumes its own session | Desktop `CutOffAgentTests` (5), `WasRunningTests` ("A_resumed_card_agent_carries_on…"), `DiedOnStartTests`, Core `RunningAgentsTests` | `CutOffAgentTests` for the board rule; `DiedOnStartTests` for process death |
| 13 | The footer and panel say the sync state in words | Desktop `SyncLineTests` (8), `SyncPanelTests`, `SyncApiTests`, Core `SyncState` text in `SyncRoundTests` / `SyncWordsTests` | Core `SyncWordsTests` for wording; Desktop `SyncLineTests` for the one drawn line |
| 14 | Something pulled by a round reaches the open app | Desktop `SyncRoundAppTests`, `SettingsSyncAppTests`, `SyncedProjectsAppTests`, `SyncedLiveTests` (theme) | `SyncRoundAppTests` once `SyncRound.Pulled` can be raised without two machines |
| 15 | Auto-sync round triggers (open, focus, timer, change, card) | Desktop `AutoSyncTests` (10), `AutoSyncCardTests` (11), `AutoSyncSkipTests` (3), `SyncNowTests` (4) | a single trigger table test over a fake round and clock; the four classes keep what each names |
| 16 | Idle close and its setting | Core `IdleCloseSettingTests`, Desktop `IdleCloseTests` (6), `IdleLimitTests` (3), `ContinueSavedTests` | Core for the setting; Desktop for the one process closing |
| 17 | Usage-limit carry on | Core `UsageLimitTests`, Desktop `AutoContinueTests`, `QueueTests` (carries on by itself) | Core `UsageLimitTests`; `AutoContinueTests` for Setup tick |
| 18 | Leaving check findings and push | Core `LeavingCheckTests` (20), `LeavingPushTests` (10), `LeavingDargTests` (13), Desktop `LeavingCheckApiTests` (6), `LeavingPanelTests` (2), `LeavingAgentsTests` | Core classes; Desktop keep one each for the API and the panel |
| 19 | Card ids duplicated and renumbered | Core `SameIdTests`, `CardRenumberTests` (6), `BoardSyncTests`, Desktop `SameIdTests`, `RenumberSyncTests`, `RenumberFollowTests` | Core `CardRenumberTests`; Desktop `SameIdTests` for the chip |
| 20 | Archived boards leave the tabs and are restored | Core `ArchivedBoardsTests`, Desktop `ArchivedBoardsTests` | Core for the rule; Desktop for the flyout |

## Proposed order of seams

Counts are **candidate tests**: tests in files that use the system today and that the seam would let run one level lower (a fake in place of the real thing, or a Core test in place of a Desktop one). They are upper bounds from the file-level flags above, and one test can be counted under two seams (a Desktop test with fake claude and a poll). Each seam's card should re-read its candidates before moving any. "Stay" is what keeps the real thing, one end-to-end test per feature.

| # | Seam | What it replaces | Candidates | Stay | Why this place in the order |
|---|---|---|---:|---:|---|
| 1 | **One `IGit`** (all eight start sites through `GitRunner`, one timeout and retry policy, one fake) | `GitRunner`, `SyncRound.RunGit`, `CardTravel.Git`, `PlanCommits.Run`, `LeavingDargStep.Git`, `DecisionReport`, `CardWait`, `AutoSync.HasChanges`; `SyncRound.UseGit`, `PlanCommits.StandIn`, `SettingsRepo.StandIn` | about 94: 34 Core tests that fake a dying or held git with a script (`RepoGitDies` 4, `RepoGitHeld` 5, `SyncRoundGitDies` 6, `SyncRoundGitLocks` 4, `SyncRoundGitCount` 7, `BoundedGit` 3, `StartFailure` 2, `PlanCommits` 2, `SettingsRepo` 1) and the 60 or so of the 69 Desktop tests that make real repos (`AutoSync*` 24, `SyncLine` 8, `LeavingCheckApi` 6, `SyncApi` 4, `LeavingPanel` 2, `CardBranchTravel` 2, `SyncPanel` 2, `PlanCommit`, `SyncNow`, the rest) | about 9 (`TwoMachines` end-to-end ones) | Smallest change (eight sites, hooks already exist), removes four copies of the retry, and is the largest single cost in the test suite (the notes put git processes at most of the minutes) |
| 2 | **`IClock` and a timer factory** | `DateTime.Now`, `DispatcherTimer`, `Task.Delay` in auto-sync (`Every`, `Quiet`), idle close, usage-reset waits, queue's 3 s tick, worktree tending, spare session, `Beat`; the `DARG_SYNC_*` variables | about 75: `AutoSync*` 24, `Queue` 15 and `QueueSweep` 6, `IdleClose`/`IdleLimit` 9, `SyncLine` 8, `AutoContinue` 2, `PickOverlap` 7, `FettleSpare` 5 (these wait real seconds today) | about 10 | Needed before seam 3: in-memory agents are only deterministic with a clock that can be advanced. 142 + 185 uses, but 1 seam today |
| 3 | **`IAgentProcess`** (or `IAgentSession`) in place of `CLAUDE_PATH` and a python process per agent | `Agent.cs` start and stdin/stdout, `Haiku.Ask`, `SpareSession` | about 300 of the 335 Desktop tests that start fake claude (board, queue, decision, report, flow and cap rules that only need an agent to report states) | about 35 (`AgentSession`, `StreamParser`, `ResumeFallback`, `DiedOnStart`, `PipeThread`, `SharedConsole`, one per start path) | The biggest drop. Cost is high: `AgentViewModel` takes a process-shaped session today (event stream, stdin queue, `SessionExited`) |
| 4 | **`IUiThread`** (dispatcher post/invoke) and a window-less view-model host | `Dispatcher.UIThread` in `MainViewModel` (45), `AgentsViewModel` (16), the API (11), views (244 hits, 57 files) | about 155 of the 173 Desktop tests that need only the window and no outside system (66 files) | about 18 (layout and screenshot tests: `Transcript`, `TitleBar`, `Smoke`, `Leak`, `HeaderHover`, `ColumnWidth`, `LabelRow`) | Lets seam 3's tests run without Skia and a `MainWindow` per test. Large; do after 2 and 3 show what is left |
| 5 | **`IFileWatch`** | 28 `FileSystemWatcher` uses in 12 files (11 Desktop) | about 30 (`ColumnSort` 8, `CardFileCache` 5, `McpServers` 9, `SyncedWatch` 3, `OffThreadReload`, `CardRenumber` watcher parts) | about 5 | Watcher tests poll for an event; a manual event source makes them synchronous |
| 6 | **`IShellOpen`** and one process starter for the 17 `UseShellExecute` opens and `Tools`, `Updater`, `Shells`, `ClaudeDraw`, `Preview`, `Plugins` | `Process.Start(... UseShellExecute = true)` in 13 view models and views; only `OpenInShell` is hooked | 0 dropped, about 17 handlers untestable today become testable | | Cheap, and stops a click test opening Explorer or a browser. **Done in WOR-0496:** every `UseShellExecute` open (`IShellOpen`, `Adapters/SystemShellOpen`, `FakeShellOpen`), the fire-and-forget starts of `Tools.Launch`, `ClaudeDraw.Start` and `Updater.StartHelper` (`IProcessStarter`, `Adapters/SystemProcessStarter`, `FakeProcessStarter`) and toasts (`IToasts`, `Adapters/WindowsToasts`, `FakeToasts`; `Notifier.Capture` and `OpenInShell` gone). **Followed processes, also WOR-0496:** `IProcessStarter.Start` gives an `IRunningProcess` (output, exit, kill, tree), used by `DevServer`, `PluginRunner`, `Updater.BuildInto`, the wsl listing in `Shells` (cached once in `MainViewModel`) and `CloseWitness` (`NameOf`); no process call is left in the files this row names. What remains in them is another seam's: files, clock, network, environment, dispatcher. |
| 7 | **gh and network** (`IGitHub`, port and listener factory) | `GitHub.UseGh`, `GH_PATH`, `GitLab`, `RemoteServer`, `ArtifactServer`, `Push` | about 25 of the 29 gh tests (Desktop `GitHubPageTests` 6, `LeakTests`, `SecondMachine`…) and about 10 of the 67 network tests | about 40 | Small and already hooked; do when seam 1 shows the shape |
| 8 | **`IEnvironment`** for `DARG_*`, `CLAUDE_*` and the instance paths (`UserHome`, `Instance`) | 33 variable names read from 30 files | 0 dropped; removes the "a test clears DARG_ variables mid-run" class of flake | | Do last: `Sandbox` handles it today |
| - | **Files: do not abstract** | `File.*` 907 + 142 hits | none | | 265 test files use real temp folders and that is the right level for file formats (Core 71 files / 577 tests use nothing else). The cost is the disk, not the code: the existing note on a RAM sandbox is the lever |

**Seam 7 status (WOR-0497, on 2026-12-15).** Done: gh, glab and the git reads `GitHub` makes (`IHubCli`), the ntfy client (`INtfyTransport`, WOR-0507), the phone server's sockets (`IRemoteListening`), the artifact server's listener (`IHttpHosting`), the model download and log of dictation (`ISpeechModelStore`) and the files and clocks of `Push` (its section is gone), `Remote`, `Artifacts` and `GitHub` (`IFileStore`, `TimeProvider`); `GitHub.UseGh` and `RemoteHost.PortOverride` are gone (the port and loopback come from instance.json `remotePort` and `remoteLoopback`). What is left in `MainViewModel.Push.cs`, `PhoneViewModel.cs` and `Dictation.cs` in `src/.editorconfig` is not this seam's: the `Dispatcher.UIThread` and `DispatcherTimer` calls belong to seam 4 (`IUiThread`) and the `DateTime.UtcNow` calls in `Dictation.cs` to seam 2 (the clock).


Order by cost against drop: 1 (small, about 94), 2 (medium, about 75, needed by 3), 3 (large, about 300), then 4 (large, about 155, optional once 3 lands), 5, 6, 7, 8. The seams that touch the most **source** are 2 (the 327 clock hits), 4 (the 245 dispatcher hits) and 1 (the 239 git hits across 35 files); the seam that touches the most **tests** is 3.

## What was not done

- Hand-checked every `Process.Start` and the git start sites; did not read every test body, so the duplicates table rests on method names and the flagged counts.
- Did not look at `Darg.Mobile`, `Darg.Android`, `tools/` or the PowerShell test scripts.


