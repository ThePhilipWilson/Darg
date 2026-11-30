# WOR-0253: Queues: default to a full-sweep flow, keep status visible, fix Resume

- **Status:** Backlog
- **Priority:**
- **Type:** Task
- **Labels:** queues
- **Created:** 2026-11-30
- **Done:**

## Description

> Philip is not convinced by queues.
>
> 1. Cards in a queue lose status tracking (the agent/state info that shows on a card outside a queue).
> 2. Continuing/resuming a queue does not seem to work.
> 3. Queues should default to a "full sweep" flow that takes each card all the way to done as a minimum, rather than the plain default agent.
>
> Also consider other improvements: show per-card live status (agent state, QA, waiting on you) on the board tiles while queued; make Resume reliably carry on past a failed/stopped card and say why it is paused; surface what the queue is doing and what it is waiting on in one line; let a queue stop at QA or at done as a setting.

Make queues safe to leave running. A queued card shows the same live status it shows on the board, Resume actually carries on, and a new queue takes each card to done by default. It does that through a work → agent QA → rework loop (Philip's pick, 2026-11-30), not the plain card agent that parks the card in QA.

**Where:**
- Queue logic: `src/Darg.Core/CardQueue.cs` (`QueueRun.Next`, `NextBatch`, `Resume`, `Pause`, `StateOf`; `QueueWith` for the profile/flow choice; `CardQueue.Flow`).
- Running it: `src/Darg.Desktop/ViewModels/QueuesViewModel.cs` (`Step`, `AgentOf`, `Toggle`, the lane's `Refresh` / `Said` / `Doing` line, `RunText` / `RunTip`); the API in `MainViewModel.Queues.cs` (`queue-run`, `queue-new`, `queues`).
- Lane tiles: `src/Darg.Desktop/ViewModels/BoardViewModel.cs` (`_lane`, `LaneTile`, `Tiles()` against `Shown()`, `CardAgentChanged`), `BoardViewModel.Queues.cs`, the `QueueLanes` template in `Views/BoardView.axaml`.
- Flows: `FlowStore` (starter flows are written into the instance's `flows/`; only `designer-engineer-qa.md` exists today), `FlowRun`.
- Leads, not yet checked:
  - `AgentOf` counts only agents still in the list, and a finished card agent leaves it (`AgentsViewModel.TaskOver`). So a started card whose agent has gone may read as None or Stopped, which would pause the queue again straight after Resume.
  - A flow's stage agents may not count as the card's agent at all.
  - Tile status may only be refreshed for `Shown()` (the lists), not for the lane.

**Done when:**
- A queued card's tile in the lane shows the same agent line and state (working, asking, in QA, waiting on you, failed) as in its list, and updates as the agent changes. An integration test fails without the fix.
- After a pause on a failed or stopped card, ▶ Resume (and the API's `queue-run`) starts the next card and doesn't pause again on the same one. The lane says why it paused and on which card. An integration test with fake agents covers this, flow-run cards included.
- A new starter flow, "Full sweep", is written to `flows/` like the existing starter: an engineer, then a QA agent that `Sends back to` the engineer until `VERDICT: PASS`, then the card moves to done.
- A new queue (the + Queue form, and the API's `queue-new` without `flow` or `profile`) defaults to Full sweep. "Default agent" is still a choice, and existing queues keep what they have.
- The lane's one status line always says what the queue is doing or waiting on: which card, which agent, why it paused.
- `pwsh -File tools/test.ps1` passes, and CLAUDE.md's queue paragraph is updated.

**Questions left:**
- A per-queue "stop at QA or at done" setting is mentioned as an extra. Is it in scope here, or a card of its own?
