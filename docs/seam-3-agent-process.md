# Seam 3: the claude process (WOR-0492)

What is behind `IAgentProcess` / `IAgentLauncher` and what is still in the files the card named. The remaining banned calls in them are not the claude process: each belongs to another seam of `docs/seams-inventory.md`, so those files keep a baseline section until that seam lands. Counts are the compiler's (`tools/banned-baseline.ps1`, survey build).

| File | Banned calls left | Seam that owns them |
|---|---|---|
| `src/Darg.Core/Agent.cs` | `DateTime.UtcNow` 4, `Environment.GetEnvironmentVariable` 6 (`ANTHROPIC_MODEL`, `CLAUDE_CONFIG_DIR`), `File` 3 (reading a picture to send), IDISP007 1, SEAM001 1 (`AgentSession.LeftBehind`, the names of what an agent may leave running, swapped by `AgentCleanupTests`) | 2 clock; 8 environment; files are not abstracted; the static hook goes when `LeftBehind` is passed in with the launch (left) |
| `src/Darg.Core/Haiku.cs` | `Directory` 1 (the empty folder questions are asked from) | files |
| `src/Darg.Core/SpareSession.cs` | `File` 2 (the texts a key is made from), IDISP007 1 | files |
| `src/Darg.Desktop/ViewModels/AgentsViewModel.cs` | clock 15 (`DateTime`, `DateTimeOffset`, `Environment.TickCount64`), `DispatcherTimer` 20, `Dispatcher.UIThread` 15, `File` 17, `Directory` 11, IDISP 5, SEAM001 2 (`DiskPaths`, `ResetClock`) | 2 clock; 4 UI thread; files; the two hooks are a clock and a disk reader |
| `…/AgentsViewModel.WasRunning.cs` | `DateTime.Now` 1 | 2 clock |
| `…/AgentsViewModel.Worktrees.cs` | `Directory` 1 | files |
| `…/AgentViewModel.Machine.cs` | `DateTimeOffset.Now` 1 | 2 clock |
| `…/MascotViewModel.cs` | clock 5, `DispatcherTimer` 12, `Dispatcher.UIThread` 4, `File` 6, `Directory` 8 | 2, 4, files |
| `…/QueuesViewModel.cs` | `DateTime.UtcNow` 2, `DispatcherTimer` 6, `Dispatcher.UIThread` 5, `File` 1 | 2, 4, files |

No `Process` or `ProcessStartInfo` call is left in any of them: the shell opens `AgentsViewModel` had went to `IShellOpen` (WOR-0496), and every call that started or watched claude went to the launcher.

Moved by this card: every `Process` / `ProcessStartInfo` call that started or watched claude (`AgentSession`, `Haiku.Ask`, the relaunch after a start Windows refused, the shared console, the leftover watching) is in `Adapters/` (`ProcessAgentLauncher.cs`, `ChildProcesses.cs`, `SharedConsole.cs`, `Pipes.Process.cs`), reached through `IAgentLauncher`. `ChildProcesses`, `SharedConsole` and the `Process` half of `Pipes` are the process adapter itself, so they moved as files.

Tests on the fake: `FakeAgentLauncher` (Core.Tests, linked into Desktop.Tests), `AgentProcessContract` (fake and real), `AgentSessionOnFakeTests`, `InMemoryAgentTests`, `MemoryClaude` (an app whose agents run on the fake) used by `AgentCapTests`. Still on `tools/perf/fake_claude.py`, one per start path: a card agent started by Work on, a resumed agent after a restart (`AgentCapTests.A_waiting_agent_still_waits_after_a_restart…`), Fettle's chat and spare session, the Haiku one-shot, and the protocol tests (`AgentTests`, `ResumeFallback`, `DiedOnStart`, `PipeThread`).
