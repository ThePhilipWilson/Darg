# AUT-0004: Sync on open, on switching, on focus, on a timer and after changes

- **Status:** Backlog
- **Priority:**
- **Type:** Task
- **Labels:**
- **Blocked by:** AUT-0003
- **Created:** 2026-11-25
- **Done:**

## Description

Run the round without being asked: `AutoSync` in Desktop starts one for every project with a `darg` branch at open (staggered), for a project switched to, for the project on screen when the window gets focus (neither within a minute of the last), every 5 minutes for all, and 30 seconds after the last change a watcher sees in `.darg` (ignoring `.mine` files and the lock). One round at a time per project; a trigger during a round queues one more. Unsaved text in the open card or note is saved first. `DARG_SYNC_SECONDS` and `DARG_SYNC_QUIET_MS` shorten the timings for tests. A project switched off in Setup never syncs, as the Question settles. The scheduler takes any folder and branch so the per-user settings repo can join it later.

**Where:** `src/Darg.Desktop/ViewModels/AutoSync.cs` (new), `src/Darg.Desktop/ViewModels/MainViewModel.cs`, `src/Darg.Desktop/MainWindow.axaml.cs`, `src/Darg.Desktop/ViewModels/SetupViewModel.cs`, `tests/Darg.Desktop.Tests/`

**Done when:** integration tests with the other-machine helper show a card moved on the other clone appearing on the board after a focus, after a switch and after the timer, a burst of three card moves pushed as one commit after the quiet time, and a project switched off pushing nothing; each test fails with its trigger taken out; the suite passes.
