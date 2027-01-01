---
name: verify-darg
description: Launch, check and drive a real debug build of Darg (Avalonia/.NET 10, Windows) to see a change working, with a screenshot as proof. Use when asked to run, screenshot or QA Darg, or when a card's How to check section needs the app, not just tests. Covers a fresh-build check, a throwaway instance, driving by the Darg API and UI Automation, evidence and cleanup, plus a per-feature map of commands and what to see.
---

# verify-darg

Darg is a desktop app: unit tests don't show a view, and `dotnet test` **does not rebuild the app** (it rebuilds Core and the tests only), so the exe you launch can be an old build. This skill builds, proves the build is fresh, launches it on a throwaway instance, drives it and saves evidence. Read `CLAUDE.md` first; the per-feature detail is in `docs/features/`.

**One command does the whole loop** (about 2 minutes with a build, 30 s with `-NoBuild`), from the checkout you want to check (a card's worktree, say), never another checkout's:

```
pwsh -File .claude/skills/verify-darg/verify.ps1            # build, doctor, launch, move a card, screenshot, cleanup
pwsh -File .claude/skills/verify-darg/verify.ps1 -NoBuild   # the exe is already built from this checkout
pwsh -File .claude/skills/verify-darg/verify.ps1 -KeepOpen  # leave the app up to drive it further; close it yourself
```

It prints `PASS`/`FAIL` per check, ends with one line, exits 1 on a FAIL, and puts everything in `.shots/verify-<time>/` (ignored, small): `verify.log`, `1-before.png`, `2-after.png`, `build-stamp.txt`, the throwaway `home/` and `proj/`. Quote the log's lines in your report and name the screenshots.

## Launch

- The exe: `src/Darg.Desktop/bin/Debug/net10.0-windows10.0.19041.0/Darg.Desktop.exe`. Build with `dotnet build src/Darg.Desktop/Darg.Desktop.csproj` (`NUGET_PACKAGES=D:/nuget/packages`; if restore fails on a fallback package folder, see the `NuGet.config` note in `D:\GitHub\CLAUDE.md`).
- Start it with `Start-Process -WindowStyle Normal` (from Claude's shell without it the process has no window at all).
- **Never point it at the real instance to try something.** `DARG_HOME=<folder>` makes a throwaway one (an `instance.json` with `projects`, `remotePort: 0`, `remoteLoopback: true`); `verify.ps1` writes one with project id `verify`, a board `Main` (To Do, In Progress, QA, For Human Attention, Done) and cards `V-0001`, `V-0002`. `CLAUDE_PATH` pointing at a `claude.cmd` that runs `tools/perf/fake_claude.py` (and `FAKE_SECONDS`, `FAKE_LOG`) makes agents cost nothing; `GH_PATH` does the same for `gh` with `tools/perf/fake_gh.py`.
- `DARG_SECTION=Board|Agents|Preview|Terminal` opens that section of the first project; `DARG_AGENT="prompt"` starts an agent there (in `DARG_AGENT_CWD` if set).
- A cold first start can take 40 s to show a window; later ones about 5 s. Wait for `MainWindowHandle`, don't sleep a fixed time.

## Doctor: is this the right, fresh build?

Do this before believing anything the app shows. `verify.ps1` does it and fails if:

1. **Stale build**: `Darg.Desktop.dll` is older than the newest `.cs`/`.axaml`/`.csproj` under `src/Darg.Desktop` or `src/Darg.Core`. Cause: you ran `dotnet test` (or edited after the last build) and launched the exe. Fix: `dotnet build` again.
2. **Wrong checkout**: the running process's path isn't this checkout's exe (another worktree, or the installed copy under `%LOCALAPPDATA%\Programs\Darg`). Check `(Get-Process -Id $pid).Path`.
3. **Process older than the build**: a Darg already running from before the build. Its `StartTime` must be after the dll's write time.
4. Note the commit (`build-stamp.txt` has the branch and short sha) and whether tracked files are uncommitted; say which commit you verified in the report.

A second Darg on the machine (Philip's own) holds port 47817 with a different token: never call the API without the token from **your** `DARG_HOME/artifact-token`.

## Drive

Prefer the API and the files over clicking; use UI Automation for what only the UI does.

- **The API**: `http://localhost:<port>/api/<token>`, the token in `<DARG_HOME>/artifact-token`. The listener is an `HttpListener` (Windows lists its port under the system process, not the app's), so `Get-NetTCPConnection -OwningProcess` finds nothing: probe listening ports with your token (`verify.ps1` does, and prints the port). `GET` it lists every command with its usage line; `POST .../<command>` with a JSON body runs one, e.g. `move-card` `{project, card, column}`, `cards`, `card`, `boards`, `agents`, `agent`, `work-on`, `show`, `sync`, `sync-now`.
- **A card's Status line** in its `.md` file (under `<boards>/<board>/items/`) is what the board reads; editing it moves the card, as does `move-card`.
- **UI Automation** (`System.Windows.Automation`): Avalonia exposes buttons by name; find them among the window's Button descendants (a `NameProperty` condition on the whole tree can miss), press with `InvokePattern`; `AutomationElement.FocusedElement` says what has focus.
- **Look first**: `show` `{project, section}` brings a section up; `DARG_SECTION` does it at launch.
- The exact commands and what you should see per feature are in the map below.

## Evidence

- `pwsh -File tools/shot.ps1 -ProcessId <pid> -Out x.png` captures only that app window (PrintWindow, works when covered). Read the PNG back yourself and say what it shows: a screenshot you didn't look at is not evidence.
- Logs in the instance folder (`<DARG_HOME>`): `crash.log` (must not exist), `exits.log` (why it closed), `stalls.log` (UI freezes), `perf.log`, `agents.log`.
- The integration tests' pictures are in `.shots/integration` after `tools/test.ps1 -Integration`.
- In a report: the commit verified, the command you ran, the `PASS`/`FAIL` lines, the screenshot paths, and what you could not check.

## Cleanup

`verify.ps1` closes the app (`CloseMainWindow`, then `Stop-Process` after 8 s) unless `-KeepOpen`. If you launched by hand, stop your own pid, never `Stop-Process -Name Darg.Desktop` (that kills Philip's copy). Leave `.shots/verify-*` for the reader; never put a worktree or a build output in `.shots`. Don't touch `.darg/` (Darg's) and never write cards into a real board.

## Feature map

One short file each: the commands and what should be seen.

| Feature | File |
|---|---|
| Board, cards, columns, moving and dragging | [features/board.md](features/board.md) |
| Agents: start, transcript, messages, the fake claude | [features/agents.md](features/agents.md) |
| QA flow: the QA column, How to check, QA agents, reports | [features/qa-flow.md](features/qa-flow.md) |
| Sync of `.darg` between machines | [features/sync.md](features/sync.md) |

A feature without a file isn't mapped yet: read its `docs/features/*.md` (start at `docs/features/README.md`), verify it by the same five steps, and add a file here.
