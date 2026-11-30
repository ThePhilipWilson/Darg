# WOR-0254: Fettle-made cards should be at least amber quality

- **Status:** QA Ready
- **Priority:**
- **Type:** Task
- **Labels:** fettle
- **Created:** 2026-11-30
- **Done:**
- **Moved:** 2026-11-30 15:16:31

## Description

## What is wanted
Cards that Fettle creates through the new-card command should come out rated at least amber on the card quality scale (quality 0-3), rather than the thin cards they can be now.

## Where
Fettle's system prompt and the new-card command (the path that fills in title, description, type, labels and priority). The card quality rating is what the board shows on each card tile.

## Approach
Make Fettle write a fuller description for every card it makes: what is wanted, where in the code it likely lives, and a done-when line. Check how quality is scored and make sure what Fettle writes meets the amber threshold. If it falls short, have new-card top the card up before returning.

## Done when
- A card made by Fettle from a one-line request shows amber or better on the board.
- Cards made by hand with + Card are unaffected.
- The reply link and new-card output are unchanged.

## How to check

What changed (branch `android`, commit d02dd9e): the API's new-card scores the description as the board will, and refuses one under amber (2 of 3) with a 400 that names what's missing and the shape (**What is wanted:** / **Where:** / **Done when:**), so Fettle writes it again. Fettle's briefing asks for that shape on every card and tells it to find the Where itself with a quick grep. The phone's quick-add (new-card with a board or column) and the board's + Card aren't checked. new-card's reply (id, board, file, link) is unchanged. Your pick, 2026-11-30: refuse rather than have Haiku top it up.

Try it (needs a copy holding d02dd9e: ⟳ Update the installed copy, or Pull in on the live one):
1. Ask Fettle, on this project, in one line: "make a card: the usage bar should show the weekly reset time too".
2. Open the card it links. Its star should be amber or green, and its description should have What is wanted, Where and Done when lines, with a real path for Where.
3. Fettle's transcript shows whether new-card refused it first (a 400 starting "Nothing was made") and that it called again with the gaps filled.
4. On the board, + Card with only a title still makes a card straight away.

Tests: `NewCardTests.A_card_under_amber_is_refused_saying_what_is_missing_and_one_made_shows_amber_or_better`, `NewCardTests.Fettle_is_told_to_write_what_where_and_done_when`, `TicketQualityTests.New_card_refuses_a_description_under_amber_and_says_what_is_missing`.
