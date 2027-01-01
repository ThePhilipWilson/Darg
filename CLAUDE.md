# Darg

Philip's one app for everything: per-project boards, notes, docs, code, agents, consoles and tools. Native Avalonia (C#, .NET 10), one codebase for Windows, Mac and mobile. The plan and decisions live in `docs/` (PLAN.md, the mockup, MORNING.md, PHONE-PLAN.md), which is the Docs section for this project; they moved there from the Obsidian vault on 2026-11-18 (WOR-0123), and the studio's name stays out of them as it does out of everything else here. A project's docs live in its own repo's `docs/` by default.

## C# standards: every outside call goes through a mockable interface

Nothing a feature calls outside its own scope (process, filesystem, clock, network, environment, git, gh, the claude process, file watchers, the UI dispatcher, another feature's internals) is reached directly: it goes through an interface the feature owns, with one real adapter under an `Adapters/` folder, a fake and a contract test; time is `TimeProvider`; a static mutable test hook (`UseGit`, `Capture`, `Reader`) is a missing interface. The build fails (RS0030) on a banned call outside an adapter; the calls already there are in `src/.editorconfig` with a count that may only go down (`tools/banned-baseline.ps1 -Check`, run by `tools/test.ps1`). Read `docs/csharp-standards.md` before writing C# that touches the outside, for the worked example and what to do when an outside call has no interface yet (WOR-0479).

## Dogma: prevent waste, don't tidy it up

Better to stop a process, file, copy or cost being made than to clean it up after (Philip, 2026-12-05). Before writing a watcher, reaper, janitor or "close the leftovers" step, find what makes the waste and remove that: launch things so they aren't needed, share one where many were started, don't start it at all. Cleanup is a last resort for what can't be prevented, and needs a line saying why it can't.

## Public repo: no other project names

This repo is public. Never name Philip's other projects, studios, accounts, people or private tools anywhere that gets committed: code, tests, docs, cards under `.darg/tasks`, card file names, commit messages, branch names, reports. Use the neutral stand-ins Alpha, Beta, Gamma, Delta, Project C and example-studio. The specific names to avoid are in `CLAUDE.local.md` (not committed). A name that slips in must be scrubbed from history, which means force-pushing a public repo. Before committing cards or docs, grep the staged files for those names.

## Rules that span features

Each is said in full, with its reason, in the feature file named; they are here because breaking one breaks something far from the code being changed.

- `.darg/` is Darg's: a worktree on its own `darg` branch. Agents never `git add`, commit, stash, clean or remove it, and never pull, rebase, stash or switch branches in the main checkout (a checkout of a commit that tracks `.darg` overwrites its files). Give agents absolute paths into it: it is in the main checkout only. Reach project data through `ProjectData.Root` and the path methods (`ReportStore.FolderFor`, `MistakeLog.PathFor`, `ArtifactStore.Folder`, `FlowStore.ProjectFolder`, `AgentStore.PathOf`), synced files through `SyncedFolder` / `AppSettings.FilePath` / `ModelProfiles.FilePath` / `FlowStore.Folder`; never build the path. Every reader of `.darg` skips `MineCopy.Is` files. (`docs/features/core-and-projects.md`, `docs/features/synced-settings.md`)
- A new delete or move in project data calls `DargSync.Deleting` first, or the sync round's mass-delete guard puts its files back. Every card the app makes goes through the project's `CardMaking`. Every commit message a sync round makes passes `SyncRound.Refuses` (new words go in `SyncRound.Words`). (`docs/features/sync.md`)
- No code runs `git worktree prune`: it acts on `.darg` too. Worktrees go in `.claude/worktrees/`, never `.shots/`. (`docs/features/worktrees-and-branches.md`)
- Keep the UI thread free: process starts, stdin writes, disk reads for a launch, Haiku picks, saves and toasts go off it; board reads go through `ReloadLater` and the last pass (`CardBoards`, `DoneCards`, `StillWorked`), never a read of every board in anything run often; bound lists update in place (`ListSync`). A child process's pipes are read through `Pipes`, never `ReadLineAsync` / `ReadToEndAsync` / `CopyToAsync` / `BeginOutputReadLine`. A new place that starts claude calls `SharedConsole.Use`. (`docs/features/diagnostics-and-performance.md`, `docs/features/agent-protocol.md`)
- Views take colours with `{DynamicResource Key}`, never a hex or StaticResource; a new colour gets a key in all three themes. A transcript entry keeps what it shows in its view model, never reached through its container. Anything a view model hooks onto something static or long-lived comes off in `MainViewModel.Unhook` or the project's `Close`. Code-behind that wires a view's named parts goes in `InitializeComponentState`. (`docs/features/desktop.md`, `docs/features/tests.md`, `docs/features/copies-and-publishing.md`)
- A new Darg API command gets a usage line saying what it takes; one the phone may call goes in `RemoteAccess.Commands`. (`docs/features/artifacts-plugins-api.md`, `docs/features/phone.md`)

## Layout

One line per feature; the detail (classes, files, tests, why) is in the file named above each group. Read that file before changing a feature, and keep it current (a plain path, never an `@` import, so it loads only when read).

### Core, projects and the files Darg keeps: `docs/features/core-and-projects.md`

- `src/Darg.Core`: no UI. `InstanceConfig` (instance.json, `DARG_HOME`, `DesktopSeams.InstanceFolder`), `LastProject`, `BoardStore` (card ids, ranks), `AgentSession`, `ChildProcesses`
- Core's namespaces (WOR-0486): `Darg.Core.<Feature>`, `CoreNamespaces.cs`, `ArchitectureTests` and its `Allowed` edges
- Working files in the repo (`ProjectData`, WOR-0144): `.darg/` as a worktree on the `darg` branch, `ProjectData.Root`, `Migrate`, `MineCopy`
- Project settings in the repo (`ProjectFile`, PRO-0001 to PRO-0012): `.darg/project.json` vs instance.json, `SharedKeys`, `MoveSettings`
- project.json changing under a running Darg (PRO-0010, `ProjectFileWatch`)
- A project with several repos (WOR-0045): `OtherRepos`, `RepoFor`

### Settings that travel between machines: `docs/features/synced-settings.md`

- The synced folder (`SyncedFolder`, PER-0001): `<instance>/synced/`, `SyncedWatch` applying changes live
- The settings repo (`SettingsRepo`, `SettingsSync`, PER-0008, PER-0009): connecting and keeping `synced/` in a private repo
- The synced project list (`SyncedProjects`, PER-0003, PER-0004): `synced/projects.json`, Remove everywhere, cloning from the other machine

### Saved agents: records, conversations, machines and pictures: `docs/features/saved-agents.md`

- Saved agents' paths as tokens (`PathTokens`, AGE-0001): `{repo:x}`, `{darg}`; go through `AgentStore.List`
- Saved agents in `.darg` (`AgentStore`, AGE-0003, AGE-0007): a folder per agent, `PathOf`, following the disk, `StoreCache`
- An agent's Claude conversation travels with it (`SessionCarry`, AGE-0005): `KeepConversation`, `BringIn`
- Which machine runs an agent (AGE-0006, `Machine.cs`): `RunningOn`, Take over
- Pictures go with their agent (`AgentPictures`, AGE-0004)

### Boards and cards: `docs/features/boards.md`

- A board per story (`StoryBoards`, WOR-0087): the inbox, Haiku's placing, shown boards and board order
- The All board and By state (WOR-0214, `CardStates`)
- The label chips (WOR-0269, `ChipRow`)
- Column widths (WOR-0257, `ColumnWidths`, `TileText`, `TileFit`): bind tiles to the `…Here` properties
- Archived boards (WOR-0265, `ArchivedBoards`)
- Bulk buttons (`BulkStart`, WOR-0125) and holding blocked cards back (`BlockedStart`, WOR-0173)
- Ticket quality (`TicketQuality`, WOR-0156): the 3-point star, `new-card`'s floor
- Two cards with one id (MER-0008, `CardIndex.Duplicates`)
- Card dependencies (`Blockers`, WOR-0172): Blocked by, `BlockIndex`, `BlockersFresh`
- Story cards (`StoryCards`, WOR-0217)
- Blocked by something that isn't a card (`CardWait`, WOR-0248): `Blocked:` / `Blocked until:`, `SweepWaits`
- Card decisions (`CardDecision`, WOR-0124) and agents' asks shown on the card (WOR-0243)
- New in For Human Attention (`NewInAttention`, WOR-0264)

### Card queues: `docs/features/queues.md`

- Card queues (WOR-0212, `CardQueue.cs`, `QueuesViewModel`): `QueueRun`, lanes, cut-short holds, queue profiles and flows, the Full sweep default

### Running agents: caps, memory, usage limits, idle close, models and MCP: `docs/features/running-agents.md`

- Most agents at once (`AgentCap`, WOR-0245, WOR-0332): project and instance caps, Pending agents
- Holding agents for memory (WOR-0294, `MemoryCharge`)
- Auto-continue after a usage limit (WOR-0271)
- Idle close (`IdleClose`, WOR-0209) and background tasks (WOR-0255)
- What was running (`RunningAgents`, WOR-0259): `running-agents.json`, `was-running.json`, Restart
- MCP servers (`McpServers`, WOR-0208): `--strict-mcp-config`, the Context page's ticks, `LaunchArgs`' stamps
- Model profiles (`ModelProfiles`): `profiles.md`, rules, Haiku's pick and `PickCache`, `Hooks: off`, `MCP: none`

### Card branches and agent worktrees: `docs/features/worktrees-and-branches.md`

- Commit rules (`Commits`, WOR-0039, PRO-0003)
- QA agents' worktrees (`QaWorktrees`, WOR-0277)
- Card branches (`CardBranch`, `CardTravel`, AGE-0008)
- Agent worktrees don't pile up (WOR-0275, `AgentWorktrees`): no code runs `git worktree prune`

### The Design section and the planner: `docs/features/design-and-planning.md`

- The Design section (WOR-0175, `DesignViewModel`, `PlanStore`): plan pages, Make cards, cross-plan Blocked by, plan commits, Needs you
- The planner (`Planner`, WOR-0176): + Plan, `PlanHold`, `Planner.Rebase` / `Merge3`
- Whole-project plans (WOR-0179): Features, Draft feature plans

### Reports, mistakes and what notifies: `docs/features/reports.md`

- Mistake tracking (`MistakeLog`, WOR-0037)
- Finished agent reports (`ReportStore`, WOR-0061): QA column, reports, `TaskOver`, cut-off resumes, Send back, `ReportFlow`
- What notifies (`Decisions`, WOR-0078)

### Syncing .darg between machines: `docs/features/sync.md`

- Sync conflicts (`SyncConflicts`, AUT-0001): `.mine` copies, `conflicts.json`
- Merging board.json (`BoardJsonMerge`, MER-0005)
- Id clashes and renumbering (`BoardSync`, `CardRenumber`, MER-0006, MER-0007)
- The sync round (`SyncRound`, AUT-0003): lock, commit, merge, push, the mass-delete guard (call `DargSync.Deleting` before any delete in project data)
- Auto-sync (`AutoSync`, AUT-0004 to AUT-0007): triggers, `CardMaking` (every card the app makes goes through it), push on close, the footer line, the Sync panel
- Sync in the API (AUT-0008): `sync`, `sync-keep`, `sync-now`
- Where a repo's `darg` branch pushes (`DargRemote`): private origin, `<repo>-darg` for a public one

### The leaving check: `docs/features/leaving-check.md`

- The leaving check (`LeavingCheck`, LEA-0001 to LEA-0007): findings, the push step, `.darg`, live agents, the API, the panel, the close

### Artifacts, plugins and the Darg API: `docs/features/artifacts-plugins-api.md`

- Artifacts (`Artifacts.cs`): `ArtifactServer`, `darg.send()`, `*.review.json`
- Plugins (`Plugins.cs`, HOM-0001): `plugin.json`, `darg.run`
- The Darg API (`Api.cs`, WOR-0032): commands registered in `MainViewModel.Api.cs`; give each a usage line

### The phone: remote access, notifications and the Android app: `docs/features/phone.md`

- Phone access (`Remote.cs`, AND-0002): `RemoteServer` on 47818, pairing, `RemoteAccess.Commands`
- Phone notifications (`Push`, AND-0006): ntfy, decision buttons
- Fettle from the phone (`PhoneFettle`, AND-0007)
- The phone's Needs you screen (AND-0010)
- Catch-up since the person last looked (`SinceLooked`, RIG-0014): the API's `catch-up`, shown above the phone's Needs you
- The phone app (AND-0003, `src/Darg.Mobile`, `src/Darg.Android`, not in the sln): `tools/android-setup.ps1`, `tools/android.ps1`, the Board section
- The phone with the PC off, themes, icon and release (AND-0009): `AnswerCache`, `tools/android-release.ps1`
- The phone's Agents section (AND-0005, `AgentFeed`)

### Desktop sections and extras: `docs/features/desktop.md`

- Also in Core: `NoteStore` (the notes wall, tickets), `ClaudeDraw`, `Preview` / `DevServer`
- Consoles (the Terminal section): `Shells`, saved commands per OS (PRO-0011)
- The Site section's browser is `NativeWebView`: nothing Avalonia draws shows over it
- The GitHub section (WOR-0151, `GitHub`, `GitHubDetail`)
- Desktop extras: `Notifier` (toasts), Fettle (`MascotViewModel`, `SpareSession`), transcripts (`TranscriptPanel`: never reach an entry through its container), `UserJumps`, `StickToBottom`
- Card links (`CardLinks`, WOR-0158)
- Search within an agent chat (WOR-0311, `TranscriptSearch`)
- Pictures into an agent's send box (WOR-0400, WOR-0401, `MessageImages`, `PictureInput`)
- Home (WOR-0054, `HomeViewModel`, `ProjectHome`)
- Themes (WOR-0064): views take colours with `{DynamicResource Key}`, never a hex or StaticResource; a new key goes in all three themes
- Usage bar (WOR-0069), the token ledger (`TokenUse.cs`, WOR-0249), Optimise tokens (`TokenSaver`), `WorkTimer`
- The Test runner section (WOR-0589, `TestRunner`)
- `src/Darg.Desktop`: the Avalonia app, MVVM with CommunityToolkit.Mvvm

### Flows: `docs/features/flows.md`

- Flows (`FlowStore`, `FlowRun`): flow files, checkers, the flow generator (WOR-0077)
- The Flows rail section (WOR-0097)

### The test projects: `docs/features/tests.md`

- `tests/Darg.Core.Tests`: xunit unit tests of Core; a test's board goes in a folder of its own
- `tests/Darg.Desktop.Tests` (WOR-0127): integration tests on the real `MainWindow` (`DargApp`, `Sandbox`, fake claude and gh, `app.Until`, `HoldTurns`, `[AvaloniaFact]`, `LeakTests`)

## Agents: the protocol

`claude -p --input-format stream-json --output-format stream-json --verbose --include-partial-messages --permission-prompt-tool stdio`, behind `IAgentLauncher` / `IAgentProcess` (WOR-0492); on Windows every claude Darg starts has Bash disallowed and the PowerShell tool on (`AgentShell`, WOR-0313) and runs on one shared console (`SharedConsole.Use`, WOR-0327). Partial messages, permission asks and AskUserQuestion, resume fallback, start failures: `docs/features/agent-protocol.md`.

## UI rules learned from Philip's use

- **A list must read as a list of things, not of times or cut-off text.** Chats and agents went out named "Bench · 11:00" and the first 40 characters of a prompt; it annoyed him on sight (2026-11-17). When a screenshot shows a list, check that a stranger could tell its rows apart and say what each is; generated items get a real title (`ChatTitle`).
- **Structure on disk shows as structure on screen.** A folder of docs or files is a tree that expands, not a flat list of every file (2026-11-17).
- **Drag and drop shows the thing moving** (`DragLift`), never the OS drag with nothing under the pointer.
- **Every box that sends or submits uses `views:EnterSends.Command`** (WOR-0188), never its own Enter handler: Enter sends, Shift+Enter or a typed `\` then Enter is a new line, Enter in a blank box does nothing. Editors with nothing to send (a card's description, docs, the note's paper) don't.

## Building and checking

- **The test suite is `pwsh -File tools/test.ps1`** (WOR-0127): its screen output is short on purpose (WOR-0608): the full log goes to `.shots/test-<time>-<pid>.log`, whose path is the first line printed, and the screen gets build errors, each failing test and the totals; read the log for more, or pass `-Full`. It builds, then the unit and integration tests (about 35 s to build, 2 to 4 min of unit tests, about 30 min of integration tests on three shards). `-Unit`, `-Integration`, `-Filter <name>` (matched against `Class.Method`; a filter that runs no test fails). **A task inside one area runs only that area's tests** (`-Area sync,boards`, or `-Changed`; WOR-0505, `docs/test-areas.md`); the whole suite still runs before a commit that touches shared code. One run per folder and two per machine at a time, each waiting on memory and disk. **No failing test is "unrelated":** fix it, or name it and say whether it fails without your work. A change to behaviour the app shows gets an integration test that fails without it; check a test can fail by breaking the code once. The PNGs in `.shots/integration` are how an agent sees a view. Shards, slots, the memory and disk waits, profiling a run: `docs/features/testing.md`.
- **The copy Philip uses** is published with `pwsh -File tools/publish.ps1`. **An agent running inside Darg can't publish:** closing the installed copy kills its own host, so the script refuses; ask Philip to run it from a terminal, or to use the header's ⟳ menu. The live copy (`tools/live.ps1`, hot reload), ⟳ Update, the installed rebuild and the old name Workbench (what still says it, `tools/rename-folder.ps1`): `docs/features/copies-and-publishing.md`.
- When Darg "crashed", read `exits.log` in the instance folder first, then `crash.log`; freezes are in `stalls.log`, a line a minute in `perf.log`, agent session steps in `agents.log`. Measure there before guessing at a slowdown. What an agent costs, memory and leftover processes, the perf tools: `docs/features/diagnostics-and-performance.md`.
- `NUGET_PACKAGES=D:/nuget/packages` (C: is small). `dotnet build`, `dotnet test`. `dotnet test` rebuilds only Core and the tests, not the app: run `dotnet build` before launching the exe to check a change, or you're looking at the old build.
- GitHub calls go through `gh` with the project's account's token (`gh auth token --user <account>`) in `GH_TOKEN` for that call only; the active gh account is never switched. A private repo seen with the wrong account answers 404.
- See it without clicking: `DARG_SECTION=Board|Agents|Preview|Terminal` opens that section of the first project; `DARG_AGENT="prompt"` starts an agent there (in `DARG_AGENT_CWD` if set). `tools/shot.ps1 -ProcessId <pid> -Out x.png` captures only the app's window (PrintWindow, works when covered). UI Automation can press its buttons (Avalonia exposes them by name; find them among the window's Button descendants, as a `NameProperty` condition on the whole tree can miss), and `AutomationElement.FocusedElement` says what has focus. Launch it with `Start-Process -WindowStyle Normal`: from Claude's shell without it the process runs with no window at all.
- Scratch output goes in `.shots/` (ignored), small things only: screenshots, logs, a throwaway instance. **Never a git worktree, a copy of the repo or a build output there** (WOR-0595: on 2026-12-31 `.shots` was 27 GB, mostly `qa-*` worktrees of about 1.5 GB each that agents made with `git worktree add .shots/qa-…`, and nothing removes them): worktrees go in `.claude/worktrees/` (a QA agent: the folder its prompt names, which Darg clears). For anything that writes cards or notes, point the app at a throwaway instance (`DARG_HOME=.shots/home`, with its own `instance.json` and board), never at the real vault boards.
- The exe is `src/Darg.Desktop/bin/Debug/net10.0-windows10.0.19041.0/Darg.Desktop.exe` on Windows.
