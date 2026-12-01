# AUT-0008: Sync in the Darg API

- **Status:** Backlog
- **Priority:**
- **Type:** Task
- **Labels:**
- **Blocked by:** AUT-0004
- **Created:** 2026-11-25
- **Done:**

## Description

Add `sync {project}` (state, conflicts, last syncs), `sync-now {project}` (runs a round, answers its state) and `sync-keep {project, path, keep: theirs|mine}` (settles a conflict) to the Darg API with usage lines saying what each takes, and put all three in `RemoteAccess.Commands`. Fettle can then explain why something from the other machine isn't showing, and the Leaving check feature reads `sync` instead of working the state out again.

**Where:** `src/Darg.Desktop/ViewModels/MainViewModel.Api.cs`, `src/Darg.Core/Remote.cs`, `tests/Darg.Desktop.Tests/`

**Done when:** integration tests call each command through `app.Api`: `sync` lists a conflict made with the other-machine helper, `sync-keep` settles it, `sync-now` pushes a change; a bad path or project answers a 400 with a message; the suite passes.
