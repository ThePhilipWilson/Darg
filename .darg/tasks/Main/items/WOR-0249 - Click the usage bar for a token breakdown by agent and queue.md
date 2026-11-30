# WOR-0249: Click the usage bar for a token breakdown by agent and queue

- **Status:** QA Ready
- **Priority:**
- **Type:** Task
- **Labels:**
- **Created:** 2026-11-29
- **Done:**
- **Moved:** 2026-11-30 10:18:48

## Description

Make the percent usage bar at the top clickable. Clicking it should open a breakdown of where the tokens have gone: which projects, agents, queues (and ideally cards) have used the most, so the heaviest consumers are easy to spot.

## How to check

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
