# AUT-0002: Darg's readers skip .mine files

- **Status:** Done
- **Priority:**
- **Type:** Task
- **Labels:**
- **Created:** 2026-11-25
- **Done:** 2026-12-01
- **Moved:** 2026-12-01 04:33:02

## Description

A `.mine` copy left beside a file by a sync conflict must never show as a second thing: a `WOR-0201 - Title.mine.md` in a board's items would read as a second card with the same id, and one in notes as a second note. Every reader of `.darg` leaves out `*.mine.*` files: boards (`BoardStore`, `CardIndex`), the notes wall (`NoteStore`), reports, mistakes, artifacts, flows and saved agents. Next ids ignore them too.

**Where:** `src/Darg.Core/Board.cs`, `src/Darg.Core/CardIndex.cs`, `src/Darg.Core/Notes.cs`, `src/Darg.Core/Reports.cs`, `src/Darg.Core/Mistakes.cs`, `src/Darg.Core/Artifacts.cs`, `src/Darg.Core/Flow.cs`, `src/Darg.Core/AgentStore.cs`

**Done when:** a unit test puts a `.mine` copy beside a card, a note, a report and a flow and each store lists only the original; an integration test shows the board with one tile for that card; the suite passes.
