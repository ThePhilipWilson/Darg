# AUT-0001: Keep both sides of a sync conflict

- **Status:** In Progress
- **Priority:**
- **Type:** Task
- **Labels:**
- **Created:** 2026-11-25
- **Done:**
- **Moved:** 2026-12-01 04:33:01

## Description

Make the Core piece that keeps both sides of a file two machines changed, so nothing is ever lost: the other machine's version goes in the file, this machine's beside it as `<name>.mine<ext>`, a delete against an edit keeps the edit, and each conflict is recorded in `.darg/sync/conflicts.json` (path, when, which machine wrote each side, kind). It also settles one: keep theirs, keep mine, or done after a hand edit, each deleting the `.mine` file and the record's row. Two machines' `conflicts.json` merge by path. No UI and no git calls of its own: it is given the two sides, so a pull and the first-sync migration can both use it.

**Where:** `src/Darg.Core/SyncConflicts.cs` (new), `tests/Darg.Core.Tests/SyncConflictsTests.cs` (new)

**Done when:** unit tests show a card, a note and board.json each kept with both sides, a delete against an edit keeping the edit, keep theirs and keep mine settling and leaving one file, and two `conflicts.json` files merging by path; `pwsh -File tools/test.ps1` passes.
