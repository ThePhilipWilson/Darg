# WOR-0248: Mark a card blocked with a reason and return it to the backlog

- **Status:** QA Ready
- **Priority:**
- **Type:** Story
- **Labels:**
- **Created:** 2026-11-29
- **Done:**
- **Moved:** 2026-11-29 08:24:00

## Description

A card can be waiting on something that is not another card, such as WOR-0247, which cannot start until a published build holding 4e76e82 has been installed for 7 days. Today it sits in In Progress with no agent, which reads as stalled work.

Wanted: a way to mark a card Blocked with a free-text reason. Marking it removes it from In Progress (or wherever it is) and puts it back in the backlog, and the reason shows on the card and on the board so it is clear why it is not being worked. Clearing the block leaves it in the backlog, ready to pick up. Work All and queues should skip a card blocked this way, as they do for cards blocked by another card.

Done when:
- A card has a Blocked state with a reason, set and cleared from its panel and via the API.
- Setting it moves the card to the backlog.
- The reason is visible on the card and on the board.
- Work on, Work All and queues leave it alone until it is cleared.
- WOR-0247 is marked blocked with its reason as the first use.

**Automatic:** nobody should have to mark it by hand. When Darg sees a card that cannot be worked yet, for a reason that isn't another card (the way WOR-0247 waits on a published build and then 7 days), it marks the card blocked with that reason and returns it to the backlog by itself. Likewise it clears the block when the wait is over. How it recognises the wait (the card stating a condition, or an agent reporting one when it stops with nothing to do) is for the card's agent to propose.

Added to Done when: a card that cannot start for a non-card reason is blocked and returned to the backlog with no manual step.

## How to check

**What changed** (commit `2ef3069` on `android`, pushed; WOR-0247's card in `47765ee`):

- A card can carry `- **Blocked:** reason` and, optionally, `- **Blocked until:** …` among its properties. Blocked until takes a date (`2026-12-06`), `installed <commit> + n days` (the installed copy of Darg holding that commit, read from its dll's version `1.0.0+<sha>` and checked with git), or words (never clears by itself).
- Panel: **⛔ Mark blocked…** under the Blocked by box opens a reason box and an Until box; **Block and move to the backlog** writes the lines and moves the card. A blocked card's panel shows an orange banner with the reason, what ends it, and **Clear block** (the card stays in the backlog).
- Tile: an orange chip `blocked: <reason>` (hover for the whole line). By state puts it in Blocked.
- Work on asks ("Blocked: … Start anyway?"), the API's `work-on` refuses it without `force`, Work All leaves it out and says so, queues pass it over.
- API: `block {project, card, reason, until?}`, `unblock {project, card}`; `cards` / `card` / `boards` carry `blockedReason` and `blockedUntil`.
- **Automatic (my proposal, your call to keep):** every card agent's prompt now says that if the card can't be worked yet for a reason that isn't another card, it writes the Blocked lines and stops without moving the card. Darg then does the rest: after every board read (and when a card's agent changes state, and every 10 minutes while anything is blocked) it moves a blocked card with no live agent back to the backlog, clears one whose date has come, and once the installed copy holds the commit it rewrites `installed 4e76e82 + 7 days` to the end date, so republishing can't restart the week. Darg doesn't read card prose itself: an agent started on the card (by hand, Work All or a queue) is what notices.
- WOR-0247 is marked blocked (`installed 4e76e82 + 7 days`) and is in the backlog. The installed copy (D:/Apps/Darg, built 26 Nov from 6962728) doesn't hold 4e76e82 yet, so it stays blocked until a publish that does.

**Try it** (after ⟳ Update or `pwsh -File tools/publish.ps1` from a terminal outside Darg):

1. Board, Main: WOR-0247 sits in the backlog with an orange chip `blocked: waits on a published build holding 4e76e82…`. Open it: the banner says "Darg clears it once the installed copy of Darg has held that commit long enough".
2. Once this build is the installed copy, the sweep (within 10 minutes) rewrites WOR-0247's Blocked until to a date 7 days after the publish, e.g. `2026-12-06 (installed copy has 4e76e82 since 2026-11-29; was: installed 4e76e82 + 7 days)`. On that date it clears by itself.
3. Any card in In Progress: ⛔ Mark blocked…, type a reason, Block. It lands in the backlog with the chip. Press its ▶ Work on: it asks first. ▶ Work All leaves it out ("left out 1 blocked: …"). Open it, Clear block: chip gone, still in the backlog.

Headless screenshots from the integration tests: ![the tile](D:/GitHub/ThePhilipWilson/Darg/.shots/wor-0248/blocked-tile.png) ![the panel](D:/GitHub/ThePhilipWilson/Darg/.shots/wor-0248/blocked-panel.png)

**Tests:** `pwsh -File tools/test.ps1 -Filter CardWaitTests` (16 unit, 4 integration); the whole suite passed (1057 unit, 332 integration). `ColumnSortTests.Moving_a_card_restarts_its_time_in_the_column_whoever_moves_it` failed once in the first full run and once in three runs alone; it passed 10 of 10 on both this branch and the base afterwards. Its test now waits for the board's first read before editing a card (likely race: a late first read only learns the column, so nothing is stamped).
