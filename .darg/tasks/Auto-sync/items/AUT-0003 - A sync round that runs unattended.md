# AUT-0003: A sync round that runs unattended

- **Status:** Backlog
- **Priority:**
- **Type:** Task
- **Labels:**
- **Blocked by:** AUT-0001
- **Created:** 2026-11-25
- **Done:**

## Description

Make the `.darg` branch feature's Sync now round safe to run with nobody watching: take a lock in the worktree's git folder so two Darg copies on one machine never run git in the same `.darg` at once (taken over after 2 minutes with no live holder); commit with a message made from counts only and a `Machine:` trailer; fetch and merge, retrying once when Darg wrote a file meanwhile; keep both sides of every conflicted file through the conflict keeper; push; raise `Pulled` with the changed files; and end in a state (synced, syncing, to push, offline, can't push with git's reason, conflict count, no remote, off). Add a test helper with a bare remote and a second clone that plays the other machine, for this card and the ones after it.

**Where:** `src/Darg.Core/` (the sync round the `.darg` branch feature adds; `SyncState` new), `tests/Darg.Core.Tests/`, `tests/Darg.Desktop.Tests/` (the other-machine helper)

**Done when:** tests against a bare remote show a commit message with counts and no titles, a second Darg process waiting on the lock, an offline remote giving the offline state with the changes kept, a conflicting card ending with both sides kept and the conflict state, and `Pulled` naming the files the merge changed; the suite passes.
