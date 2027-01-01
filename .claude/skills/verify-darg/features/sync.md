# Sync (`.darg` between machines)

Detail: `docs/features/sync.md`. Code: `SyncRound`, `AutoSync`, `BoardJsonMerge`, `SyncConflicts`, `DargRemote`. `.darg/` is a worktree on its own `darg` branch: **never** `git add`, commit, stash, clean or remove it, and never pull, rebase or switch branches in a main checkout. Verify only on a throwaway project.

A throwaway needs a remote: make a bare repo (`git init --bare <out>/remote.git`), `git remote add origin <it>` in the throwaway repo, and tick Sync .darg in the project's Setup (or set it in `.darg/project.json`). Never point this at a real GitHub remote: a first sync may create a private `<repo>-darg` repo on GitHub (`gh` is faked by `GH_PATH` = `tools/perf/fake_gh.py`).

| Check | Do | Should see |
|---|---|---|
| State | `POST sync {project:"verify"}` | `on`, `branch` (whether `.darg` is on its darg branch yet), `running`, `state.kind` (`synced`, `syncing`, `to-push`, `offline`, `cant-push`, `conflict`, `no-remote`, `off`), `conflicts`. |
| First sync | `POST sync-now {project:"verify", confirm:true}` | The result line (files pulled and pushed). Without `confirm` a project not yet on its branch is refused. The footer's line and Sync now button agree with it. |
| Push | Change a card, `sync-now` | `state.kind` `synced`, `ahead: 0`; `git -C <bare> log darg` has a commit whose message passed `SyncRound.Refuses`. |
| Conflict | Edit the same card line in two clones of the throwaway, sync both | `conflict` with the file listed; a `.mine` copy beside it; `POST sync-keep {project, path, keep:"theirs"}` (or `mine`, `done`) clears it and removes the `.mine` files. |
| Delete guard | Delete many cards, `sync-now` | The mass-delete guard puts the files back unless the code called `DargSync.Deleting` first. |

Traps: readers of `.darg` skip `MineCopy.Is` files; card ids can clash between machines (`BoardSync`, `CardRenumber`); `board.json` merges as JSON (`BoardJsonMerge`). Tests: `tools/test.ps1 -Area sync`.
