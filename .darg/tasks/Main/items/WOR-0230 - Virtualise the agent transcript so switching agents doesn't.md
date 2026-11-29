# WOR-0230: Virtualise the agent transcript so switching agents doesn't freeze

- **Status:** QA Ready
- **Priority:**
- **Type:** Task
- **Labels:** performance
- **Created:** 2026-11-25
- **Done:**
- **Moved:** 2026-11-29 07:45:00

## Description

The first trace's hotspot 2, never carded and still there (`docs/performance.md`, "Second trace" (WOR-0223)). Switching to an agent builds its whole transcript: the Agents view's transcript is an `ItemsControl` with a `StackPanel` in a `ScrollViewer`, so nothing is virtualised.

Measured again on 25 Nov (`tools/perf/load.ps1` on a throwaway instance, 4 fake chat agents of about 500 transcript entries each, 12 switches): **each switch froze the window 1.6 to 2.7 s**, about 40% of it GC; the GC heap went from 68 to 453 MB, with 18 gen2 collections and 7.1 s of GC pause in that one minute. In the first trace it was 0.6 to 1 s per switch with shorter transcripts, so it grows with how long an agent has run. The real log can't separate it out (it sits in the 217 s "in no section"), and it is the likely reason the real instance's GC heap sits at 200 to 490 MB.

**Where:** `src/Darg.Desktop/Views/AgentsView.axaml` (the `ScrollViewer x:Name="Scroll"` with the `ItemsControl` bound to `Items`), its code-behind's scroll handling, and the transcript templates in `App.axaml` (shared with Fettle).

**Done when:**
- The transcript uses a virtualising panel (or shows the newest entries with a "show earlier" step), so a switch builds only what is on screen.
- Following the newest entry while an agent works, scrolling up through the history, and folding and unfolding long entries all still work, in the Agents view and in Fettle.
- The same load run (4 agents of about 500 entries, 12 switches) holds the window under 300 ms per switch, and the doc's Second trace part records it.
- An integration test opens an agent with a long transcript and checks that only a screenful of entries is built.

## How to check

**Round 2 (29 Nov), after the QA notes below.** Commits 10e4f7c and a7ddd97 on `android` (https://github.com/ThePhilipWilson/Darg/commit/10e4f7c). The transcripts (Agents view, Fettle, a planner's chat) no longer use Avalonia's `VirtualizingStackPanel`; they use Darg's own `TranscriptPanel` (`src/Darg.Desktop/Views/TranscriptPanel.cs`). It places every entry by the heights of the entries above it (measured where built, else the average), so the first entry is always at the very top. The old panel kept the positions it had guessed, which is why reading back to the start hit blank space and then jumped forward. `StickToBottom` now judges your scrolling from each move of the offset, leaving out the moves the panel makes while replacing guesses. Before, the two netted out, and a page up could read as a move down.

Checked here:
- `TranscriptTests.Scrolling_up_to_the_start_of_an_uneven_transcript_goes_steadily_up_and_lands_on_the_first_entry` pages, then wheels, from the newest entry to the first in two shapes of chat. It fails on the old panel ("the first entry is built 39885 px down the list") and passes on the new one. The whole suite passed: 1009 unit, 328 integration.
- Real window, with QA's UI Automation scripts on the load instance's 500-entry chat. Page Up reached Step 0 at 0% after 180 pages and stayed there a page later (it was 16.1%, then Step 80). 670 small steps up from Step 20 never went forward and settled on Step 0 at 0% (it jumped to Step 19 before).
- Load run (`pwsh -File tools/perf/load.ps1 -Cards 4 -Transcripts 500 -Switch -Rounds 3 -Section Agents -Wait 0 -StallMs 100 -Keep`), three times: switches returned in 4 to 10 ms. The worst stall among the switches was 108 ms in two runs and 388 ms once, so one run in three went over the card's 300 ms. GC heap 102 MB. Recorded in `docs/performance.md`, Second trace.

To try (⟳ Update, or `dotnet build` and the debug exe):
1. Agents: open a long agent and scroll up to the very top with the mouse wheel, then with Page Up or by clicking above the thumb. It should go steadily up and land on the first message, with nothing blank above it and no jump forward.
2. Scroll back down to the bottom while an agent works: it should follow new lines again. Scrolled up in the middle, it should stay put while the reply grows.
3. Fettle: in a long chat, open a tool step's ▸ and fold it again.
4. Look for the scrollbar thumb changing size as you scroll a long chat. A little is expected, because heights not yet built are guessed. Say if it bothers you.

Screenshots: ![page up, at the first entry](D:/GitHub/ThePhilipWilson/Darg/.shots/wor-0230-r2/page-after-step0.png) ![wheel, at the first entry](D:/GitHub/ThePhilipWilson/Darg/.shots/wor-0230-r2/wheel-after-step0.png). Rerunning QA's `scroll-jump.ps1` from its own folder replaced the two page-up pictures the QA notes below link to, so those now show the fixed behaviour. QA's wheel pictures are as they were.

## QA notes (2026-11-27)

- **Fails: scrolling up to the start of a long transcript jumps the view forward.** In the real window (debug build at a80b868, the load instance's 500-entry chats), scrolling up step by step reaches the first entry with the scrollbar still short of the top and blank space above that entry. Scrolling on up then throws the view forward. Page-up steps (UI Automation `LargeDecrement`, from the bottom): Step 0 showed with the thumb at 16.1% and about 500 px of empty space above it, and the next page up showed Step 80/81. Seen twice, the same both times. Wheel-sized steps (`SmallDecrement`, from 8%): Step 0 showed at 2.2%, and about 40 steps later the view jumped to Step 19. A person reading back to the start of a chat gets thrown forward instead. Dragging the thumb to the top (`SetScrollPercent 0`) does land on Step 0 at 0%. The StackPanel had exact heights, so this is new with this card. Likely cause, not proven: `VirtualizingStackPanel` estimates the heights it hasn't built from the ones it has, these entries range from one line to about 550 px (a Read with a 4,000-character result), and the offset isn't corrected when the first entry comes into view. `TranscriptTests` doesn't catch it: it sets the offset to 0 directly and steps up only 10 times from halfway. Screenshots: ![reached the first entry with space above it](D:/GitHub/ThePhilipWilson/Darg/.shots/qa-0230-r1/.shots/qa/page-reached-step0.png) ![one page up later: Step 80](D:/GitHub/ThePhilipWilson/Darg/.shots/qa-0230-r1/.shots/qa/page-after-step0.png) ![wheel steps: jumped to Step 19](D:/GitHub/ThePhilipWilson/Darg/.shots/qa-0230-r1/.shots/qa/wheel-after-step0.png). The scripts are in `D:/GitHub/ThePhilipWilson/Darg/.shots/qa-0230-r1/.shots/qa/` (`scroll-jump.ps1`, `scroll-wheel.ps1`, `scroll-content.ps1`). They read the topmost on-screen `Step N` text through UI Automation, so they judge by content, not by the scroll percent (which moves with the estimate).
- Passed: the whole suite in a worktree at a80b868 (`pwsh -File tools/test.ps1`): unit 986/986, integration 304/304 (two shards, 156 + 148), exit 0.
- Passed: the tests can fail. With only the two transcripts' panels put back to `StackPanel`, both `TranscriptTests` fail (`Assert.InRange` on built containers: 500).
- Passed: the load run from How to check (`load.ps1 -Cards 4 -Transcripts 500 -Switch -Rounds 3 -Section Agents -Wait 0 -StallMs 100 -Scroll -Keep`, with two other worktrees' test suites running on the machine). Each of the 12 agent `show`s returned in 5 to 12 ms. The only stall among the switches was 104 ms, under the 300 ms bar; the 507 ms stall was the Board section show before them. The minute of the switches: 66 MB GC heap, 3 gen2, 290 ms of GC pause.
- Passed: in the real window, scrolling up never moved the content back down until the top was reached. 400 small steps from the bottom went from Step 249 to 237, and page-up went from 249 to 0, with no reversal. A reply streaming while scrolled to the middle didn't pull the view down. Back at the bottom, it followed the reply (100% on all 12 samples over 9 s).
- Passed: Fettle's tool-step fold (`TranscriptTests`), and the planner chat on the Design page still shows and sits at its newest entry (`A_line_typed_in_plus_plan_drafts_a_plan_the_page_opens_with_its_planner_beside_it`'s planner.png).
- Not separable: during the page and wheel scripts, stalls of 320 ms, 551 ms and 1.3 s were logged. Those scripts walk the whole automation tree after each step and a fake agent was streaming at the same time, so they say nothing about the app on its own.
