# WOR-0248: Mark a card blocked with a reason and return it to the backlog

- **Status:** QA Ready
- **Priority:**
- **Type:** Story
- **Labels:**
- **Created:** 2026-11-29
- **Done:**
- **Moved:** 2026-11-29 09:17:17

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

## Decision answered 2026-11-29 08:53

**Question:** An `installed <commit> + n days` wait (WOR-0247's) is only checked by the installed copy itself; the live copy you run now can't find D:/Apps/Darg. Fix that, or accept it as is?
**Asked by:** agent 45fc23d9c8, 2026-11-29
- **Send back: let every copy find the installed one** (recommended) → back: the live and debug copies find D:/Apps/Darg (publish.ps1 records the install folder somewhere the instance reads, or Darg looks for the copy with `source.txt`), so WOR-0247 pins and clears whichever copy is running.
- **Accept as is** → done: WOR-0247 pins its date the first time the installed copy runs after a publish holding 4e76e82, and clears when the installed copy runs on or after that date.
- **Hold for now** → stay: leave it in For Human Attention.

**Context:** Everything else passed, live and in the whole suite. `InstalledCopy.Folder()` looks only at the running copy's own folder, `DARG_INSTALL` (unset here) and `%LOCALAPPDATA%\Programs\Darg` (empty here), so from the live copy it returns nothing and WOR-0247 stays blocked until you open the installed copy.

**Answer:** Send back: let every copy find the installed one (2026-11-29 08:53)

## How to check

**What changed this round** (commit `6c4151c` on `android`, pushed; the first round's work, `2ef3069`, stands as it was):

QA found that only the installed copy could check an `installed <commit> + n days` wait, because a copy not running from the install folder (the live copy, a debug build) never found D:/Apps/Darg. `InstalledCopy.Folder()` now finds it from any copy, trying these in order:

1. its own folder when that is published (`source.txt` beside it), as before;
2. `DARG_INSTALL`, as before;
3. **new:** `%LOCALAPPDATA%\Darg\installed-copy.txt`, a machine-wide file naming the install folder. `tools/publish.ps1` writes it, and so does a published copy as it starts (`InstalledCopy.NoteThisCopy` in `Program.Main`), so a build put in place by ⟳ Update counts too;
4. **new:** the `Darg.lnk` shortcuts publish.ps1 makes (Start menu, then desktop), read from the .lnk file itself. This covers a copy installed before the record file existed, which is D:/Apps/Darg today;
5. the default `%LOCALAPPDATA%\Programs\Darg`, as before.

The integration tests' `Sandbox` points the record, shortcut folders and default folder into its run folder, so no test sees the real installed copy.

**Try it:**

- From any copy now (live included): the sweep finds D:/Apps/Darg through the Start menu shortcut. I checked this on this machine from a host with no `source.txt`. It returned `D:\Apps\Darg`, build `6962728` of 26 Nov 16:23, and "not holding 4e76e82", so WOR-0247 rightly stays blocked for now.
- After the next publish (`pwsh -File tools/publish.ps1` from a terminal outside Darg) or ⟳ Update on the installed copy: `C:\Users\Philip\AppData\Local\Darg\installed-copy.txt` should exist and hold `D:\Apps\Darg`. That build holds 4e76e82, so within 10 minutes the copy you are running (live or installed) should rewrite WOR-0247's Blocked until to a date 7 days after the build, e.g. `2026-12-06 (installed copy has 4e76e82 since …; was: installed 4e76e82 + 7 days)`.

**Tests:** `pwsh -File tools/test.ps1 -Filter CardWaitTests`. The new unit test `A_copy_not_running_from_the_install_folder_finds_it_by_the_record_or_the_shortcut` fails with the record and shortcut lookups taken out; I checked that once. Whole suite passed: 1069 unit, 336 integration.

**Not checked by me:** publish.ps1 writing the record, and a published copy noting itself as it starts. Both need a publish, and an agent inside Darg can't publish.

## QA (agent 45fc23d9c8, 2026-11-29)

Built `2acc498` in a worktree of its own (`.claude/worktrees/qa-wor0248`).

- **Whole suite** (`pwsh -File tools/test.ps1`): all passed, 1057 unit and 332 integration tests, ColumnSortTests included.
- **Live run of the debug exe** on a throwaway instance with fake agents (`.claude/worktrees/qa-wor0248/.shots/qa-wor0248-live.ps1`: panel through UI Automation, API over HTTP, board files read back): 40 of 41 checks passed. The one miss was my script's mistake: it expected Work All to name a card that was sitting in a queue's lane, which Work All never sees. Checked:
  - When the app opens, the sweep moves a blocked In Progress card with no agent back to the backlog. It clears a `2026-11-01` wait and the card stays in the backlog. It leaves an `installed 4e76e82 + 7 days` wait as it is and doesn't touch a Done card.
  - A `- **Blocked:**` line quoted in a description isn't read as the property.
  - ⛔ Mark blocked… opens both boxes. Block is disabled until there is a reason. Blocking writes both lines, moves the card to the backlog in the file and in board.json, and closes the panel. The banner shows the reason, the until date and "Darg clears it on that date". Mark blocked is hidden while the card is blocked.
  - The panel's Work on asks "Start anyway". `work-on` is refused with "marked blocked … force: true". A queue holding a blocked card and a free one started only the free one. `work-all` left out both blocked cards and named them.
  - Forcing `work-on` on a blocked card leaves it in In Progress while its agent works, and once the agent stops with the block still there, the card goes back to the backlog by itself.
  - `unblock` keeps the card in the backlog; a second `unblock` is an error. `block` with a blank reason or an unknown card is refused. Clear block in the panel clears both lines.
  - Screenshots: ![the form](D:/GitHub/ThePhilipWilson/Darg/.claude/worktrees/qa-wor0248/.shots/qa-wor0248/2-mark-form.png) ![the banner](D:/GitHub/ThePhilipWilson/Darg/.claude/worktrees/qa-wor0248/.shots/qa-wor0248/4-banner.png)
- **The gap (the Decision above):** I loaded Darg.Core into a host with no `source.txt` beside it, as the live copy is. There `InstalledCopy.Folder()` returned nothing. `Build("D:/Apps/Darg")` reads 6962728 built 26 Nov 16:23. `Since("4e76e82", folder: D:/Apps/Darg)` is null, which is right since 6962728 doesn't hold it. So only the installed copy, running from D:/Apps/Darg, can pin or clear WOR-0247. The process running at QA time was the live copy (`.claude/worktrees/live`).
- **Can't be automated:** How to check step 2, the real pin once a build holding 4e76e82 is installed. It needs a publish to D:/Apps/Darg, and an agent running inside Darg can't publish (CLAUDE.md): closing the installed copy kills the agent's own host. The pure logic is covered by `An_installed_wait_pins_its_end_date…` in the unit tests.
- **Minor, no action asked:** a Done card with a leftover Blocked line still shows the chip (the sweep skips done cards). Improve All counts blocked cards; that is harmless, since Improve moves nothing.

## QA notes

### 2026-11-29 08:53

An `installed <commit> + n days` wait (WOR-0247's) is only checked by the installed copy itself; the live copy you run now can't find D:/Apps/Darg. Fix that, or accept it as is? I picked: Send back: let every copy find the installed one.
