# QA flow

Detail: `docs/features/reports.md`, `flows.md`. Code: `ReportStore` (`CheckPrompt`, `QaRunPrompt`, `Rules`) in `src/Darg.Core/Reports.cs`, `BoardColumns.Qa`, `QaWorktrees`, `FollowUpCards`, `CardDecision`. The throwaway board from `verify.ps1` already has QA (a column named QA, review, to check or testing, never the last), For Human Attention and Done.

| Check | Do | Should see |
|---|---|---|
| A card reaches QA | `POST move-card {project:"verify", card:"V-0001", column:"QA"}` | Card in the QA column. Its file needs a `## How to check` section for a QA agent to have anything to run. |
| QA one card | `POST run-qa {project:"verify", card:"V-0001"}` (🧪 Run QA) | One QA agent starts on it; the card stays in QA. Refused while another agent is live on the card. |
| QA Run All | `POST qa-all {project:"verify"}` (or the column's 🧪 QA Run All) | A QA agent named `V-0001 ... (QA)` starts per QA card with no QA agent; cards whose agent is still working are named as left out. Use the fake claude. |
| What the QA agent is told | Read `FAKE_LOG` (the first prompt sent) | "This card is in QA", the card file path, the How to check section, the QA-worktree rule, follow-up card rules, the verdict rules (Done, For Human Attention, Rework), and, when the project has a `verify-*` skill, the line telling it to use it. |
| Verdict | A QA agent moves the card by its Status line | Done: Done date added, Rank removed; needs judgement: For Human Attention, and Darg writes a decision report itself; failed: the rework column, findings under `## QA notes`. |
| Reports | Reports section; files `<instance>/projects/<project>/reports/<yyyyMMdd-HHmm>-<card>[-qa].md` | Unread reports are dotted and counted on the rail; QA reports have `status: qa` and Changed, Look at, Checked (and Left). |
| Check (not QA) | `CheckPrompt`: the card's 🔍 check | An agent builds and leaves the app running from the commit the card names, changes nothing, doesn't move the card. |
| Flow | Flows section; `POST run-flow {project, flow:"full-sweep", card}` | Stages run in order (Engineer then QA); each stage's last message goes to the next; `FLOW: STOP` ends it. |

Prompt tests without an app: `tools/test.ps1 -Filter ReportStoreTests`. Tests: `-Area reports,flows`.
