# WOR-0249: Click the usage bar for a token breakdown by agent and queue

- **Status:** QA Ready
- **Priority:**
- **Type:** Task
- **Labels:**
- **Created:** 2026-11-29
- **Done:**
- **Moved:** 2026-11-30 13:01:53

## Description

Make the percent usage bar at the top clickable. Clicking it should open a breakdown of where the tokens have gone: which projects, agents, queues (and ideally cards) have used the most, so the heaviest consumers are easy to spot.

## QA notes

### 2026-11-30 (QA agent, commit fd3b66a)

- **A resumed agent's whole history is counted again (wrong numbers).** `TokenTally` assumes a resumed claude process counts from nothing ("a resumed session is a new process that counts from nothing again", `TokenUse.cs`). It doesn't. Measured on the real CLI (2.1.326, Haiku, `.shots/qa-0249-cli/`): two turns in one process gave modelUsage input 2 then 4, cache read 0 then 59,521. `--resume` of that session in a new process, one turn: input **6**, output 9, cache read **128,478**, costUSD 0.01698. That is the earlier totals plus the new turn. A second resume, after another session had run in the same folder, gave input 8 and cache read 197,473. So it isn't only when this was the folder's last session. Darg makes a new `AgentSession`, and so a new empty tally, for every resume. The first turn after a resume therefore files the conversation's earlier totals again as that turn's use. Resumes are common: `IdleClose` closes an agent idle for 10 minutes by default and resumes it on the next message. Restarts, ⟳ Update, cut-off carry-ons, planners and Fettle chats resume too. A long chat you come back to would jump to the top of Agents, Projects and Kinds with tokens it already spent. One possible fix: keep the last totals each agent saw in its saved record, and start a resumed session's tally from them. A test with fake claude carrying totals over on `--resume` would catch it. The unit tests only cover one process (`TokenUseTests`).
- Everything else checked out:
  - The build is clean.
  - Unit tests: 1115/1115.
  - Integration: 347/348. `TokenBreakdownTests` passed: the click opens it, the rows group by project, agent, queue and card, the queued card is filed under "Night", Week reads again, a card row opens the card, and the API's `token-use` works. The author's headless screenshot shows the popup under the bar with nothing cut off.
- The one failing test is `ReportReadingTests.Work_on_a_card_with_blockers_among_400_reports_opens_only_the_blockers_reports_on_the_UI_thread` ("work-on held the UI 262-362 ms", limit 200). It also fails without this card's work: 3 out of 3 runs on d72420a, at 222-264 ms. It needs its own card.
- Not checked: the published copy with real agents and a real queue (that needs a publish, which an agent inside Darg can't do), and the "no longer listed" text on a forgotten agent's row (read in `OpenSpender`, not run).

## How to check

**Rework after QA (2026-11-30, commit `f2d85b6` on `android`):** the QA note above is fixed. A resumed claude process reports the conversation's earlier totals plus its own turn, so an agent now keeps the totals its last turn ended on, with their session, in its saved record (`TokenTotals`, `TokenSession` in agent.json). A resume of that session starts its tally from them (`AgentSession.CarryTokens`). A total that comes back lower than the kept one (a process that didn't carry them on) is still taken whole. Fake claude now carries per-model totals across `--resume` as the real CLI does. `TokenBreakdownTests.A_resumed_agent_files_each_turn_alone_not_the_whole_conversation_again` resumes once after an idle close and once after a restart: each turn is filed as 7000 tokens. With the fix switched off it gets 7000, 14000, 21000. `TokenUseTests.A_resumed_process_carries_on_from_the_totals_the_conversation_ended_on` replays QA's measured real-CLI lines: the resumed turn comes out as 2 in, 3 out, 68,957 cache read and 63 cache write, which is exactly that turn's own `usage`.

To try the resume fix live: chat with an agent, let it go idle for 10 minutes (or close and reopen Darg), and send it another message. Then open the breakdown. That agent's last turn should be about the size of its earlier ones, not the whole chat's total. Agents saved before this build have no kept totals, so their first resume can still count their history once.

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
