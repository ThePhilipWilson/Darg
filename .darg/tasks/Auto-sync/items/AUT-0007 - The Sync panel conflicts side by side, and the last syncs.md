# AUT-0007: The Sync panel: conflicts side by side, and the last syncs

- **Status:** Backlog
- **Priority:**
- **Type:** Task
- **Labels:**
- **Blocked by:** AUT-0006, AUT-0002
- **Created:** 2026-11-25
- **Done:**

## Description

Build the panel where the Question puts it. Conflicts are listed as the things they are (card id and title, note name, report), with when and which machines; opening one shows both versions side by side with the differing lines marked and Keep the PC's, Keep the Mac's (named from each side's machine), and Edit, which opens the file to merge by hand with the other version beside it and a Done that settles it. Settling starts a round. Below: the last 50 syncs on this machine (when, counts in and out, or the failure), kept in the instance folder, and Sync now with the project's on/off state.

**Where:** `src/Darg.Desktop/Views/SyncView.axaml` (new), `src/Darg.Desktop/ViewModels/SyncViewModel.cs` (new), `src/Darg.Desktop/ViewModels/MainViewModel.cs` (`Section`), `src/Darg.Core/SyncConflicts.cs`, `tests/Darg.Desktop.Tests/`

**Done when:** an integration test makes a card conflict with the other-machine helper, the panel lists it by id and title with both versions showing, Keep the Mac's leaves one card file with that text and no `.mine` file on both clones after the next round, and the footer goes back to synced; a screenshot of the panel is in `.shots/integration`; the suite passes.
