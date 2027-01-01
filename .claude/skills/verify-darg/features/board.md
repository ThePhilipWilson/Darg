# Board

Detail: `docs/features/boards.md`. Code: `BoardStore`, `BoardViewModel`, `CardIndex`. Start with `verify.ps1 -KeepOpen` (board `Main`, cards V-0001 and V-0002 in To Do).

| Check | Do | Should see |
|---|---|---|
| Board opens | `DARG_SECTION=Board` | Tabs: project `Verify`, board `Main`; columns Backlog, To Do, In Progress, QA, For Human Attention, Done; `2 of 2 cards`. |
| Move a card | `POST move-card {project:"verify", card:"V-0001", column:"In Progress"}` | Answer `Moved V-0001 to In Progress on Main.`; the card sits in In Progress in the next screenshot; its file says `**Status:** In Progress`; V-0002 untouched. |
| Move by file | Edit V-0002's `**Status:**` line to `Done`, add a `Done` date, delete the `Rank` line | Within a few seconds the card is in Done (hidden unless Show completed is ticked). |
| Read back | `POST cards {project:"verify"}`, `POST card {project:"verify", card:"V-0001"}`, `POST boards {project:"verify"}` | Each card has `column`, `blockedBy`, `agent`; `boards` lists columns, empty ones too. |
| Make a card | `POST new-card {project:"verify", title:"...", description:"**What is wanted:** ... (20 words or more) **Where:** `x` **Done when:** ..."}` | A 400 names what is missing; success lands in the inbox board's backlog. Throwaway instance only. |
| Filter | Type in "Filter by ID, title or description..." by UI Automation | Only matching cards stay. |
| Dependencies | Add `- **Blocked by:** V-0002` to V-0001's properties | V-0001 shows blocked; `work-on` for it is refused until V-0002 is in QA or done. |

Traps: the card id prefix and `nextId` live in `board.json`; an agent never edits `board.json` (`AgentsNeverEditBoardJsonTests`). Several cards with one id show as duplicates (`CardIndex.Duplicates`). Tests: `tools/test.ps1 -Area boards`.
