# WOR-0230: Virtualise the agent transcript so switching agents doesn't freeze

- **Status:** QA Ready
- **Priority:**
- **Type:** Task
- **Labels:** performance
- **Created:** 2026-11-25
- **Done:**
- **Moved:** 2026-11-29 08:29:12

## Description

The first trace's hotspot 2, never carded and still there (`docs/performance.md`, "Second trace" (WOR-0223)). Switching to an agent builds its whole transcript: the Agents view's transcript is an `ItemsControl` with a `StackPanel` in a `ScrollViewer`, so nothing is virtualised.

Measured again on 25 Nov (`tools/perf/load.ps1` on a throwaway instance, 4 fake chat agents of about 500 transcript entries each, 12 switches): **each switch froze the window 1.6 to 2.7 s**, about 40% of it GC; the GC heap went from 68 to 453 MB, with 18 gen2 collections and 7.1 s of GC pause in that one minute. In the first trace it was 0.6 to 1 s per switch with shorter transcripts, so it grows with how long an agent has run. The real log can't separate it out (it sits in the 217 s "in no section"), and it is the likely reason the real instance's GC heap sits at 200 to 490 MB.

**Where:** `src/Darg.Desktop/Views/AgentsView.axaml` (the `ScrollViewer x:Name="Scroll"` with the `ItemsControl` bound to `Items`), its code-behind's scroll handling, and the transcript templates in `App.axaml` (shared with Fettle).

**Done when:**
- The transcript uses a virtualising panel (or shows the newest entries with a "show earlier" step), so a switch builds only what is on screen.
- Following the newest entry while an agent works, scrolling up through the history, and folding and unfolding long entries all still work, in the Agents view and in Fettle.
- The same load run (4 agents of about 500 entries, 12 switches) holds the window under 300 ms per switch, and the doc's Second trace part records it.
- An integration test opens an agent with a long transcript and checks that only a screenful of entries is built.

## Decision answered 2026-11-29 08:29

**Question:** On a long chat whose entries vary in height, the scrollbar thumb changes size and jumps along the bar as you scroll, though the text itself moves steadily. Is that acceptable?
**Asked by:** agent (QA, round 2), 2026-11-29

![the thumb at the newest entry, a little way up, and at the first entry](D:/GitHub/ThePhilipWilson/Darg/.shots/qa-0230-r2-qa/thumb-compare.png)

- **Accept it** (recommended) → done: the card is done and the thumb stays as it is.
- **Make the thumb steadier** → back: the card goes back for the thumb's size and position to change less as entries are built.
- **I'll look in the app first** → stay: the card stays here until you've tried it.

**Context:** Everything else on the card passed (see QA round 2 below). This is How to check's item 4, a matter of feel that no check can decide. In the real window, on a 500-entry chat of short lines then tall replies, the thumb was 2.7% of the bar at the newest entry, 0.3% a little way up and 1.3% at the first entry (about 20 px, 5 px and 10 px tall), and its position jumped from 83% to 41% while the text scrolled steadily. On the load run's even chat it held within 1%.

**Answer:** Make the thumb steadier (2026-11-29 08:29)

## How to check

**Round 3 (29 Nov), after "Make the thumb steadier".** Commits cc019ed and a4e99e2 on `android` (https://github.com/ThePhilipWilson/Darg/commit/cc019ed). The thumb's size is the view over the sum of every entry's height, and the heights of entries not yet built were guessed from the average of the built ones, so it swung as you scrolled. `TranscriptPanel` now measures the entries off screen while the app is idle: a few at a time in 8 ms slices at background priority, each entry built, measured and given back in the same slice, so still only a screenful is kept. The heights go into the scrollbar together every 250 ms. Within a moment or so of a transcript showing (about a second for 500 entries) every height is known and the thumb holds still. Until then, an entry not yet measured is guessed from measured entries of the same kind. A transcript that isn't showing (another project's tab, Fettle closed) isn't measured. Rounds 1 and 2's work (the panel, steady scrolling to the start, following) is unchanged.

Checked here:
- New test `TranscriptTests.The_scrollbar_thumb_holds_its_size_and_moves_steadily_on_an_uneven_transcript` pages from the newest entry to the first on the uneven chat and the load run's chat. It checks the thumb's size stays within 5%, its position never moves down the bar, and no more than a screenful is ever built. With the idle measuring switched off it fails: "the thumb's size went from 0.20% to 2.40% of the bar". Whole suite: 1057 unit, 333 integration, all passed. A first run had shard 1's test process die with no stack (exit code 1, no runtime error event) and two `ColumnSortTests` fail (a `board.json` "used by another process", then a 30 s wait). Shard 1's 171 tests then passed in one process with crash capture on, `ColumnSortTests` passed alone, and the second whole run passed.
- Real window, QA's `thumb-shots.ps1` on QA's uneven chat (500 entries, short lines then tall replies): the thumb was 1.285% of the bar at the bottom, at its smallest and at the top (it was 2.7%, 0.3% and 1.3%). Its position went 82.8, 65.6, 48.3, 31.1 and 13.9% in even steps. On the load run's chat, all 180 page-ups showed 0.555% and the thumb never went back down.
- Load run (`pwsh -File tools/perf/load.ps1 -Cards 4 -Transcripts 500 -Switch -Rounds 3 -Section Agents -Wait 0 -StallMs 100 -Keep`): every agent `show` returned in 4 to 17 ms. No stall of 100 ms or more came during the twelve switches (the 109 to 187 ms stalls were at start-up). Recorded in `docs/performance.md`, Second trace.

To try (⟳ Update, or `dotnet build` and the debug exe):
1. Agents: open a long agent, wait a second, then scroll from the bottom to the top with the wheel, Page Up or a click above the thumb. The thumb should stay the same size and move steadily up the bar.
2. Open an agent you haven't opened since starting Darg and look at the thumb straight away. It may change size once or twice in the first second while heights are measured, then hold.
3. Check rounds 1 and 2's points still hold: the top lands on the first message with nothing blank above it, it follows new lines at the bottom, and a Fettle tool step folds and unfolds.

## QA round 2 (2026-11-29)

Checked at a2bebe2 in a worktree of its own (`.shots/qa-0230-r2`), with other sessions' test suites running on the machine (CPU 54 to 90%). The scripts are in `D:/GitHub/ThePhilipWilson/Darg/.shots/qa-0230-r2-qa/`.

- **Passed: scrolling up to the start, in the real window** (`scroll-real.ps1`, on the load instance's 500-entry chat, reading the topmost on-screen entry through UI Automation). Real `WM_MOUSEWHEEL` notches, posted to the window: from the newest entry, 2,712 notches went steadily up to the first entry at 0%, with nothing going forward and no blank space above it, and 40 more notches stayed there. 2,712 notches back down went steadily to the bottom. The scrollbar's page step (the same as clicking above the thumb) took 180 pages to reach the first entry at 0%, with nothing going forward; one more page stayed there. ![wheel at the top](D:/GitHub/ThePhilipWilson/Darg/.shots/qa-0230-r2-qa/wheel-after-top.png)
- **Passed: following** (`follow.ps1`, `follow2.ps1`). At the bottom while the agent streamed: 100% on all 12 samples. Wheeled up 300 notches: the same entry stayed at the same screen position for 8 samples while the reply grew under it. Wheeled back to the bottom while it was still working (the view's share shrinking as it grew): 100% on all 12 samples.
- **Passed: Fettle** (`fettle.ps1`, `fettle-fold.ps1`). A long Fettle chat (a 30 s fake turn, 150 tool steps) followed at 100% while it worked, with only 4 step heads built. A step's ▸ opened to ▾ and folded back, its head staying at the same y, and the chat followed again back at the bottom. A Read step has nothing to unfold (`ToolItem.SetResult` keeps results only for errors and Bash, PowerShell, Grep and Glob), so the fold with content is covered only by `TranscriptTests`.
- **Passed: the load run** (`load.ps1 -Cards 4 -Transcripts 500 -Switch -Rounds 3 -Section Agents -Wait 0 -StallMs 100`, 10 runs). Every `show` returned in 4 to 140 ms. Each switch's own stall was 100 to 183 ms. Stalls of 300 to 720 ms came at the first Board show, before any switch. In runs 3, 6 and 10 a second stall (974, 440 and 637 ms) came right after a switch's own stall; run 10's stack sample caught it in `StallWatch.Log` → `File.AppendAllText`, the stall logger writing the previous stall's line to `stalls.log` on the UI thread while the disk was busy. That makes it the measuring, not the panel (the other two weren't sampled). The same load on the build before this card (262428e): switch stalls of 113 to 116 ms. The doc's Second trace records the rework.
- **Passed: the tests can fail.** With the three transcripts' panels put back to `VirtualizingStackPanel`, `Scrolling_up_to_the_start_of_an_uneven_transcript_goes_steadily_up_and_lands_on_the_first_entry` fails ("wheel step 210: the first entry is built 39885 px down the list"); the other two `TranscriptTests` pass.
- **Failed, but not this card's: the whole suite** (`pwsh -File tools/test.ps1`): unit 1009/1009, integration 327/328. `ReportReadingTests.Work_on_a_card_with_blockers_among_400_reports_opens_only_the_blockers_reports_on_the_UI_thread` failed ("work-on held the UI 335 ms", against a 200 ms bar), then 3 out of 3 times alone (341 to 376 ms). It fails just the same without this card: 3 out of 3 at 262428e (229 to 441 ms). A wall-clock bar on a loaded machine; it needs its own ticket.
- **Not this card's, worth a ticket:** Page Up from the keyboard doesn't scroll a transcript after clicking in it, because the click gives nothing focus. It is the same on the build before this card. With the scroll viewer focused, Page Up works on both (a throwaway headless test, not committed).
- **Not this card's, worth a ticket:** `StallWatch.Log` writes `stalls.log` on the UI thread, so a slow disk turns a logged stall into a second, longer one.
- **For Philip: the thumb** (the Decision above). `thumb.ps1` and `thumb-shots.ps1` measured it; a headless run on the test's uneven chat swung 15× (3.2% → 0.21% → 1.25%).

## QA notes (2026-11-27)

- **Fails: scrolling up to the start of a long transcript jumps the view forward.** In the real window (debug build at a80b868, the load instance's 500-entry chats), scrolling up step by step reaches the first entry with the scrollbar still short of the top and blank space above that entry. Scrolling on up then throws the view forward. Page-up steps (UI Automation `LargeDecrement`, from the bottom): Step 0 showed with the thumb at 16.1% and about 500 px of empty space above it, and the next page up showed Step 80/81. Seen twice, the same both times. Wheel-sized steps (`SmallDecrement`, from 8%): Step 0 showed at 2.2%, and about 40 steps later the view jumped to Step 19. A person reading back to the start of a chat gets thrown forward instead. Dragging the thumb to the top (`SetScrollPercent 0`) does land on Step 0 at 0%. The StackPanel had exact heights, so this is new with this card. Likely cause, not proven: `VirtualizingStackPanel` estimates the heights it hasn't built from the ones it has, these entries range from one line to about 550 px (a Read with a 4,000-character result), and the offset isn't corrected when the first entry comes into view. `TranscriptTests` doesn't catch it: it sets the offset to 0 directly and steps up only 10 times from halfway. Screenshots: ![reached the first entry with space above it](D:/GitHub/ThePhilipWilson/Darg/.shots/qa-0230-r1/.shots/qa/page-reached-step0.png) ![one page up later: Step 80](D:/GitHub/ThePhilipWilson/Darg/.shots/qa-0230-r1/.shots/qa/page-after-step0.png) ![wheel steps: jumped to Step 19](D:/GitHub/ThePhilipWilson/Darg/.shots/qa-0230-r1/.shots/qa/wheel-after-step0.png). The scripts are in `D:/GitHub/ThePhilipWilson/Darg/.shots/qa-0230-r1/.shots/qa/` (`scroll-jump.ps1`, `scroll-wheel.ps1`, `scroll-content.ps1`). They read the topmost on-screen `Step N` text through UI Automation, so they judge by content, not by the scroll percent (which moves with the estimate).
- Passed: the whole suite in a worktree at a80b868 (`pwsh -File tools/test.ps1`): unit 986/986, integration 304/304 (two shards, 156 + 148), exit 0.
- Passed: the tests can fail. With only the two transcripts' panels put back to `StackPanel`, both `TranscriptTests` fail (`Assert.InRange` on built containers: 500).
- Passed: the load run from How to check (`load.ps1 -Cards 4 -Transcripts 500 -Switch -Rounds 3 -Section Agents -Wait 0 -StallMs 100 -Scroll -Keep`, with two other worktrees' test suites running on the machine). Each of the 12 agent `show`s returned in 5 to 12 ms. The only stall among the switches was 104 ms, under the 300 ms bar; the 507 ms stall was the Board section show before them. The minute of the switches: 66 MB GC heap, 3 gen2, 290 ms of GC pause.
- Passed: in the real window, scrolling up never moved the content back down until the top was reached. 400 small steps from the bottom went from Step 249 to 237, and page-up went from 249 to 0, with no reversal. A reply streaming while scrolled to the middle didn't pull the view down. Back at the bottom, it followed the reply (100% on all 12 samples over 9 s).
- Passed: Fettle's tool-step fold (`TranscriptTests`), and the planner chat on the Design page still shows and sits at its newest entry (`A_line_typed_in_plus_plan_drafts_a_plan_the_page_opens_with_its_planner_beside_it`'s planner.png).
- Not separable: during the page and wheel scripts, stalls of 320 ms, 551 ms and 1.3 s were logged. Those scripts walk the whole automation tree after each step and a fake agent was streaming at the same time, so they say nothing about the app on its own.

### 2026-11-29 08:29

On a long chat whose entries vary in height, the scrollbar thumb changes size and jumps along the bar as you scroll, though the text itself moves steadily. Is that acceptable? I picked: Make the thumb steadier.
