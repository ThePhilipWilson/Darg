# AUT-0005: Sync around making a card, and on close

- **Status:** Backlog
- **Priority:**
- **Type:** Task
- **Labels:**
- **Blocked by:** AUT-0004
- **Created:** 2026-11-25
- **Done:**

## Description

Two triggers with deadlines. Before a card is made (a note's ticket, + Card, the API's `new-card`, Make cards on a plan, an issue to a card), pull first, given at most 3 seconds and skipped when offline, then run a round straight after rather than waiting the quiet time, as the project plan's answer on id clashes asks. On close, and before ⟳ Restart and Update, commit at once and push as the close Question settles, with "Pushing…" showing while it waits. Everything that makes a card goes through one helper so a new path can't miss it.

**Where:** `src/Darg.Desktop/ViewModels/AutoSync.cs`, `src/Darg.Desktop/ViewModels/MainViewModel.Cards.cs`, `src/Darg.Desktop/ViewModels/NotesViewModel.cs`, `src/Darg.Desktop/ViewModels/DesignViewModel.cs`, `src/Darg.Desktop/ViewModels/RestartViewModel.cs`, `src/Darg.Desktop/MainWindow.axaml.cs`

**Done when:** integration tests show a card made with the remote ahead pulling first and the new card on the remote right after, a card made offline made within 3 seconds, and closing with a change pushing it before the window goes (or leaving it counted to push, per the answer); the suite passes.
