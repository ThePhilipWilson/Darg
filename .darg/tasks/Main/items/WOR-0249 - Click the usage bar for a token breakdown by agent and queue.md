# WOR-0249: Click the usage bar for a token breakdown by agent and queue

- **Status:** QA Ready
- **Priority:**
- **Type:** Task
- **Labels:**
- **Created:** 2026-11-29
- **Done:**
- **Moved:** 2026-11-30 14:45:00

## Description

Make the percent usage bar at the top clickable. Clicking it should open a breakdown of where the tokens have gone: which projects, agents, queues (and ideally cards) have used the most, so the heaviest consumers are easy to spot.

## QA notes

### 2026-11-30, second pass (QA agent, commit 3149f37)

- **After Darg restarts, a resumed turn is still filed wrong: sometimes counted twice, sometimes nearly lost.** The real CLI doesn't carry on from the conversation's last turn. It carries on from the session's last `cost-state` line in its `.jsonl`, and it writes that line only when its process exits cleanly. Darg keeps the totals from the end of every turn (`AgentRecord.TokenTotals`), so the two disagree whenever a process ended without exiting cleanly. That happens on closing Darg, ⟳ Update, a crash, or a cut-off turn.
  - **How I measured it:** I ran the debug build from this commit on a throwaway instance (`.shots/qa-0249-live/`) with one real Haiku chat, driven through the API. Turns 1, 3 and 4 are Claude's own per-message `usage` from `~/.claude/projects/D--GitHub-ThePhilipWilson-Darg--shots-qa-0249-live-repo/fc423960-….jsonl`; turn 2 matches what Darg filed. Darg's entries are in `.shots/qa-0249-live/home/token-use.jsonl`.
  - **Turn 1:** a new session. Claude: 2 in, 3 out, 0 cache read, 70,607 cache write. Darg filed the same. ✓
  - **Turn 2:** after `close-agents`, a resume (the idle-close path). The process exited 0 and wrote `cost-state` = turn 1. Darg filed 2 / 3 / 61,132 / 9,514. ✓
  - **Turn 3:** Darg closed (the turn-2 process ended with no `cost-state` written), reopened, and a message sent. Claude's turn: 2 / 3 / 70,621 / 64. Darg filed **4 / 6 / 70,621 / 70,671** at $0.0148. That is turn 1 counted again. The process reported `cost-state` (turn 1) plus turn 3. That is below Darg's kept turn-2 totals, so `Fell` took it whole.
  - **Turn 4:** Darg closed and reopened again. Claude's turn: 2 / 3 / 70,660 / 64. Darg filed **0 / 0 / 39 / 0** at $0.0000004. The turn is nearly lost: the process again reported `cost-state` (turn 1) plus this turn, and Darg subtracted its kept turn-3 totals.
  - The How to check says "close and reopen Darg" is fixed. On the real CLI it isn't. It is the bug class of the first QA note, on the restart path.
  - The new integration test passes because fake claude carries totals from a `usage` line it writes after **every** turn. The real CLI carries them from `cost-state`, written only on a clean exit.
  - **One possible fix:** before a `--resume`, take the carry-on base from the session `.jsonl`'s last `cost-state` line (its `modelUsage`; `BringIn` already handles that file), not from the agent's kept totals. With no `cost-state`, the base is zero.
  - **Tests to add:** make fake claude write its `usage` line only on a clean exit (stdin closed), not per turn. Then the test's restart case (`DargApp.Reopen`, which ends processes as a crash does) would show both errors: a turn counted twice, then one nearly lost.
- Everything else checked out:
  - The build is clean.
  - Unit tests: 1116/1116.
  - Integration: 353/354 (`pwsh -File tools/test.ps1`). Both `TokenBreakdownTests` pass.
  - The idle-close resume is right on the real CLI (turn 2 above).
  - The API's `token-use` groups the turns by agent.
  - A temporary QA test (not committed) clicked the bar, then a forgotten agent's row: it shows "no longer listed" and the breakdown stays open. A kept agent's row opens that agent in Agents and closes the breakdown. Every group's shares add to 100%.
- The one failing test is `ReportReadingTests.Work_on_a_card_with_blockers_among_400_reports_opens_only_the_blockers_reports_on_the_UI_thread`: work-on held the UI 288 ms, against a 200 ms limit. It also fails without this card's work: 3/3 on `d72420a` in the first pass, and again on `d72420a` this pass. It needs its own card.
- **Not checked:** the published copy with a real queue. An agent inside Darg can't publish.

### 2026-11-30 (QA agent, commit fd3b66a)

- **A resumed agent's whole history is counted again (wrong numbers).** `TokenTally` assumes a resumed claude process counts from nothing ("a resumed session is a new process that counts from nothing again", `TokenUse.cs`). It doesn't. Measured on the real CLI (2.1.326, Haiku, `.shots/qa-0249-cli/`): two turns in one process gave modelUsage input 2 then 4, cache read 0 then 59,521. `--resume` of that session in a new process, one turn: input **6**, output 9, cache read **128,478**, costUSD 0.01698. That is the earlier totals plus the new turn. A second resume, after another session had run in the same folder, gave input 8 and cache read 197,473. So it isn't only when this was the folder's last session. Darg makes a new `AgentSession`, and so a new empty tally, for every resume. The first turn after a resume therefore files the conversation's earlier totals again as that turn's use. Resumes are common: `IdleClose` closes an agent idle for 10 minutes by default and resumes it on the next message. Restarts, ⟳ Update, cut-off carry-ons, planners and Fettle chats resume too. A long chat you come back to would jump to the top of Agents, Projects and Kinds with tokens it already spent. One possible fix: keep the last totals each agent saw in its saved record, and start a resumed session's tally from them. A test with fake claude carrying totals over on `--resume` would catch it. The unit tests only cover one process (`TokenUseTests`).
- Everything else checked out:
  - The build is clean.
  - Unit tests: 1115/1115.
  - Integration: 347/348. `TokenBreakdownTests` passed: the click opens it, the rows group by project, agent, queue and card, the queued card is filed under "Night", Week reads again, a card row opens the card, and the API's `token-use` works. The author's headless screenshot shows the popup under the bar with nothing cut off.
- The one failing test is `ReportReadingTests.Work_on_a_card_with_blockers_among_400_reports_opens_only_the_blockers_reports_on_the_UI_thread` ("work-on held the UI 262-362 ms", limit 200). It also fails without this card's work: 3 out of 3 runs on d72420a, at 222-264 ms. It needs its own card.
- Not checked: the published copy with real agents and a real queue (that needs a publish, which an agent inside Darg can't do), and the "no longer listed" text on a forgotten agent's row (read in `OpenSpender`, not run).

## How to check

**Second rework (2026-11-30, commit `cf1fd8a` on `android`):** the second QA note is fixed. Before a `--resume`, Darg now reads the session file's last `cost-state` line, as the real CLI does, and starts the turn tally from it. With no such line it starts from zero. It reads the file off the UI thread in `BringIn`, after the previous process has finished exiting, since a clean exit is what writes the line. The totals kept in agent.json by the first rework (`TokenTotals`, `TokenSession`) are gone. Old agent.json files that still carry them load fine, and those agents' resumes are now right too.

- **Tests:** fake claude now writes its `cost-state` line only on a clean exit (stdin closed), and resumes from it. `TokenBreakdownTests.A_resumed_agent_files_each_turn_alone_not_the_whole_conversation_again` resumes after an idle close, then after two restarts with the process killed. Each turn is filed as 7000 tokens. With the first rework's code it files 7000, 7000 and loses the other two. `TokenUseTests.A_resume_after_processes_that_never_exited_cleanly_carries_on_from_the_last_cost_state_line` replays your turns 3 and 4 with the real CLI's `cost-state` line. Each comes out as 2 in, 3 out, 64 cache write and its own cache read.
- **Live, real Haiku** (`pwsh -NoProfile -File .shots/wor-0249-live/run.ps1` from the repo, after `dotnet build`; it runs the repo's debug exe and spends four short Haiku turns): debug build, throwaway instance, one chat. The chat was resumed after `close-agents`, after Darg was closed normally, and after Darg was killed. Darg filed 2/3/18,273/85,102, then 2/3/93,885/9,535, then 2/3/103,395/70, then 2/3/103,440/70. Each matches that turn's own `usage` in the session `.jsonl` exactly. The same script on the first rework's build gave your pattern: 4/6/121,670/85,174, then 0/0/45/0.

To try it in your copy: chat with an agent, close Darg (or ⟳ Update) and reopen it, then send the chat a message. Do it twice. Open the breakdown. Each of that agent's turns should be about the size of the others, never the whole chat again and never near zero.

**What changed** (branch `android`, commits `5c4094f` and `6d6fd8f`):

- Darg now records every agent turn's tokens in `token-use.jsonl`, beside instance.json. Each turn is filed under its project, agent, kind (card work, QA, chat, Fettle…), card, and the queue that started the card. Claude Code's result line counts tokens from the start of the process, so Darg takes the difference for each turn. I measured that on the real CLI on 2026-11-30. Entries are kept for 8 days.
- A click on the usage bar in the header opens "Where the tokens went". You can pick the 5-hour window (the default), Today or Week. It shows sections for Projects, Agents, Queues, Cards, Kinds of agent and Models. Each row has a share bar, a percent, its tokens and its turns, heaviest first, with Show all past the top 5. A click on an agent's or card's row opens it.
- The API's `token-use` command gives Fettle and the phone the same breakdown: `{period?, by?, top?}`.
- Choices I made for you:
  - **Shares are by cost at API prices, not raw tokens.** Raw counts are mostly cheap cache reads, and cost weighs models and token kinds roughly the way usage does.
  - **Only Darg's own agents are counted.** Terminal sessions and Haiku's one-line answers (model picks, titles) aren't in it, and the popup says so.
- It starts empty: only turns that end after this build is running get counted.

**Try it:** update with ⟳ (or `pwsh -File tools/publish.ps1` from a terminal). Let a few agents take turns, ideally one started by a queue. Then click the bar (the `42%` and `⏱ 2h 59m` at the top right).

**Look for:**

- The popup opens below the bar, with nothing cut off at either edge.
- The heaviest project, agent and card sit at the top, and the percents in each section add up to about 100%.
- A queued card's agent shows under its queue's name.
- Clicking an agent row opens that agent. An agent that is already forgotten says "no longer listed".
- Clicking a card row opens the card.
- Switching to Week reads again.

Headless screenshot from the integration test (fake agents, so only two equal turns):

![the breakdown](D:/GitHub/ThePhilipWilson/Darg/.shots/wor-0249/token-breakdown.png)
