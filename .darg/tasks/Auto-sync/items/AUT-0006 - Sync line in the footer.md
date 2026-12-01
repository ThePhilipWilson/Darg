# AUT-0006: Sync line in the footer

- **Status:** Backlog
- **Priority:**
- **Type:** Task
- **Labels:**
- **Blocked by:** AUT-0004
- **Created:** 2026-11-25
- **Done:**

## Description

Show the project on screen's sync state on the right of the footer: "synced 2 min ago" (ticking), "syncing…", "3 changes to push", "offline · 3 changes to push", "can't push: <reason>", and "1 conflict" in the `Warn` colour, with today's `FooterLine` kept on the left. A click opens the Sync panel. A project tab whose sync has a conflict gets a small `Warn` dot. A new conflict notifies too only if the notify Question says so. Colours come from theme keys, never hex.

**Where:** `src/Darg.Desktop/MainWindow.axaml`, `src/Darg.Desktop/ViewModels/MainViewModel.cs`, `src/Darg.Desktop/ViewModels/SyncLineViewModel.cs` (new), `tests/Darg.Desktop.Tests/`

**Done when:** integration tests with screenshots in `.shots/integration` show each state's text after the matching round (synced, to push, offline, conflict), the tab dot on a project not on screen, and a click opening the Sync panel; the suite passes.
