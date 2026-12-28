# Using Darg, section by section

What each section of the app is for and how to use it, in the order the rail lists them, then the header's pages and Fettle. How the parts work underneath is in [architecture.md](architecture.md); what happens to a card as it moves is in [cards-and-qa.md](cards-and-qa.md).

Each project is a tab across the top (the tab bar is also the title bar; drag it to move the window). Each project's rail lists the sections that project has switched on in [Setup](#setup). The header carries the usage bar, 🍃 Optimise tokens, the `today …` timer, the 🎨 button (Settings), 🔧 Tools, the ⟳ menu (Update or Restart) and Setup ([architecture.md](architecture.md#things-that-run-beside-the-app)). Fettle sits in the corner.

## Home

Every project opens here. Tiles for cards in the board's middle columns, agents working or needing you (refreshed every 3 s), the newest artifacts and the last commits, above the README (the first repo's, then the others', then the docs folder's README or index.md). The README shows its pictures, including badges and HTML `<img>` with width and `align="center"`. ✎ Edit opens it in [Docs](#docs); with no README an agent can draft one.

## Board

Jira-style boards in markdown. **Each board is a story**; one is the inbox (named Inbox, Main or Backlog, else the first). A note's ticket and + Card land in the inbox, and then Haiku moves the card to the story board it fits, from each board's name and newest 15 titles; its reply is refused unless it is exactly one board's name, and a card picked up meanwhile stays (WOR-0087).

- **Board tabs** (WOR-0149): one tab per board. A plain click shows only that board; Ctrl+click adds it or takes it off (never the last). Extra boards show as stacked rows (three share the height, more scroll, 320 px minimum); filter, chips, Show completed and Work on N apply to every row; dragging a card to another row moves it to that board and keeps its id.
- **Ticket quality star** (WOR-0156): beside every card's id, a star out of 3, a point each for saying what's wanted (20 words or more), where it lives (a `Where:` label or heading, a file or path, code in backticks) and when it's done (a `Done when:` label or heading, acceptance, expected, repro steps or a checklist). Red at 0 or 1, amber at 2, green at 3; the tooltip says what's missing. `TicketQuality` in Core reads the description and the sections after it, but not How to check, QA notes or a Decision. It follows the file, so ✦ Improve (whose prompt carries the score and asks for those labels) moves it.
- **Filter and chips**: by text and label. Cards have a type (Task, Bug, Story…), guessed from the text if not given (`CardTypes.Guess`, which also catches bugs written as prose).
- **Column ⋯ menu** (WOR-0146): rename, minimize (stored as `"minimized"` in `board.json`), remove (the cards go to the first column), sort: Manual, A-Z, Newest or Longest in column, plus Reverse. The sort is a view order kept in `column-sorts`; a drag inside a sorted column is refused with a reason. A card gets a `Moved:` line whenever its column changes (also stamped when a Status is edited outside Darg).
- **Default columns** (WOR-0120): they include For Human Attention (renamed from "Needs Phil Attention"); boards without one gain one before Done, once (`attentionColumn: true` in `board.json`, so a deleted column stays deleted).
- **Wrap up into stories** (WOR-0074): the Done column's ⋯ menu starts an agent that groups Done cards into stories and asks first. Each story gets a doc under `Stories/` and a Story card in Done; the members go to Completed (hidden unless Show completed is ticked, files kept).
- **Card panel**: click a card to edit its title, description and labels. Its buttons: ▶ Work on this, ✦ Improve this card, 🧪 Run QA, ↩ Send back, ✓ Done and 🔔 For human attention (on a card in QA), ✓ Mark done (moves any open card to the last column), 📋 Report. A card in Done offers none of the agent actions. A `## Decision` shows at the top with its options. The ✕ top left closes without saving.
- **Card links** (WOR-0158): a card id in Fettle's replies, agent transcripts, docs and reports is a link that opens the card's panel ([architecture.md](architecture.md#card-links)).
- **Bulk** (WOR-0125): ▶ Work on N and ✦ Improve N act on picked cards; ▶ Work All (n) sits at the top of the backlog, a To Do column and the working column; 🧪 QA Run All (n) on QA. Above 3 agents the column asks "Start n agents?" first. A card that fails to start is named in the status line and the rest start.

What those buttons do together is in [cards-and-qa.md](cards-and-qa.md).

## Notes

The post-it wall: one `.md` per note with Obsidian properties, columns in `wall.json`. Drag notes between columns, drag column headers to reorder (Ticketed and Archive stay put).

- **Make it a ticket**: creates a card in the inbox. The title is the first short sentence or the first words plus "…" and the description keeps the whole note (`NoteStore.TicketText`). Haiku then retitles it in the background; its reply is refused unless it is one short line in the note's own words, and a card you renamed meanwhile is left alone (WOR-0082).
- **Ticketed and archived notes**: a note with a ticket shows in a Ticketed column. Once its card is Completed it moves to `notes/archive/`, and comes back if the card reopens. Archive (n) in the toolbar shows them; notes aren't archived by hand.
- **Polaroids**: a polaroid note shows a square crop on the wall and the whole picture when opened.

## Docs

The project's docs folder as a tree that expands (a folder of docs is a tree, never a flat list), drawn as markdown with a finder. Links between docs open the doc they name: relative markdown links (`[guide](guide.md)`, opened at the doc rather than the heading) and `[[wikilinks]]`. Card ids link to their cards. Edit, then Save or Ctrl+S. Pictures resolve relative to the open doc's folder. These docs follow the rules at the end of [README.md](README.md#how-these-docs-are-written).

## Design

The project's plans, for anything from one feature to the whole project (WOR-0175, the design in [FEATURE-PLANNING.md](FEATURE-PLANNING.md#the-design-section)). Each plan is a markdown file in the docs folder's `design/`; on the left they show as a tree (a feature plan under the project plan its `parent:` names, drafts and dropped ones marked, each with its cards done out of its cards), on the right the picked plan as a page in its parts:

- **Goals, Not doing and Design**: read as markdown; ✎ Edit turns the part into a box, and Save writes only that part back into the file.
- **Questions**: each choice only you can make, its options as buttons with the recommended one first. A tap (or an answer of your own) writes the `**Answer:**` line under the question, with your name and the date; Change shows the options again.
- **Cards** (or **Features**, for a project plan): a proposed card shows its ticket score and what it waits on; a made one its column, the agent at work on it and its open blockers, read from the boards each time, and clicking it opens the card's panel. A feature linked to its own plan opens that plan.
- **Log**: the reports of the plan's made cards, newest first.

Nothing about progress is written into the plan file, and the page commits nothing: an edit made there is left for you or the next agent in the repo to commit (Philip's call, 2026-11-20). The header's ▦ button shows the plan's story board.

## Agents

All the project's agents with a transcript that draws what Claude Code does: markdown replies, images, diffs, write previews, questions and permission prompts inline. How agents run is in [architecture.md](architecture.md#agents).

- **Tabs** (WOR-0150): All plus one per board above the list; a click filters, Ctrl+click combines, and agents with no card show under All.
- **Header**: shows the model profile picked and why; a card agent's header has ↗ WOR-xxxx to show its card.
- **Needing you**: a "!" pip on the rail and the project tab means an agent needs you.
- **Saving**: agents are saved after every turn and resume after a restart; × forgets one.
- **Dictation**: the mic by the message box dictates at the caret (WOR-0118).
- **Several repos**: the Agents box and the Terminal toolbar show a repo picker when the project has several repos.

## Flows

Multi-agent pipelines, one markdown file each: `# Name`, `Max rounds: n`, a `## Role` section per stage. A stage whose brief starts `Sends back to: Role` is a checker ending with `VERDICT: PASS|FAIL`; any stage can end with `FLOW: STOP`.

- **Where they live**: shared flows are in the instance's `flows/`; a project's own are in its `.darg/flows/` (shown as "Name · this project"). The starter `designer-engineer-qa.md` is written the first time.
- **Running one**: from a card (context menu, panel) or the Flows section. Each stage is an agent handed the previous stages' last reply, fully automatic, and a run lasts only while the app does. Running one switches to [Agents](#agents).
- **Making one** (WOR-0077): the **+** generates a new flow from what you type (basic or art, this project or shared); an art flow follows the project's art skill by name, uses Forge and ends in an image review.

## Reports

Finished-agent reports, newest first, unread dotted and counted on the rail. When agents and Darg write them, and their format, is in [cards-and-qa.md](cards-and-qa.md#reports-darg-writes-itself).

- **Kinds**: a kind filter, shown as tabs, each with its count: All reports, Finished tasks, Investigations (including CNR), QA reports.
- **Reading**: Mark unread, Mark all read, Unread only, Show card; commits link to GitHub. Reports show markdown pictures and links.
- **Clean up**: archives QA reports of Done cards and writes any missing done report.
- **Stories**: the Story dropdown and Archive story move finished reports to `reports/archive/<story>/`; Archive (n) browses them and Restore brings them back. QA and undecided decision reports are never archived.
- **Decisions**: a pending decision report offers ✓ Approve and ↩ Send back.

## Artifacts

Pages agents made, shown in a web view. How they're served and how `darg.send()` and image reviews work is in [architecture.md](architecture.md#artifacts). A native web view is a native window, so nothing Avalonia draws (Fettle, popups) shows over it.

## Mistakes

Each project's `mistake_log.md`, newest first, with category counts; a category at three entries is marked red, because three of a kind is when a runtime gate beats another rule (WOR-0037). Darg only reads it; agents write it (every project agent's briefing tells it to log corrections). ✗ Mistake beside ✎ Draw tells the agent to log its last reply. The file name matters: the global unlogged-mistake hook matches `mistake_log.md`.

## Context

What an agent in this project starts with (☰ on the rail): the `CLAUDE.md` and `CLAUDE.local.md` files Claude Code loads (user's, each folder down to the repo, other repos'), the project's Claude memory files and Darg's default context. The picked file is drawn as markdown; Open sends it to its app. The user's `~/.claude/philip/*` detail files and skills are not listed (a choice, WOR-0145).

## Code

Each repo as a tree of git's file list, a finder, Changed only, tabs, syntax colouring (TextMate), git status. Editing is supported: type, ● marks an edited tab, Ctrl+S saves, closing an edited tab warns once. The editor can't be driven through Windows' accessibility interface, so typing in it has only been tried by hand.

## GitHub

Everything GitHub shows about the project's repos, so the browser isn't needed (WOR-0151). A tab per repo when there are several, then a tab per kind: Overview, Actions, Pull requests, Issues, Commits, Branches, Releases, Notifications. Each kind is a list with the picked one in full beside it.

- **Actions**: a run's jobs and steps, GitHub's annotations (failures first) and the failed job's log cut to the lines that say why, with the whole log a click away.
- **Pull requests and issues**: a PR's checks, files and conversation in order; an issue's comments.
- **Commits, releases, notifications**: a commit's diff; a release's notes and assets; a notification opens what it's about.
- **Cards**: an issue, a PR or a failed run (with its log excerpt) becomes a card with → card.
- **Writes**: ✓ Mark read is the only one; the agent runs all git and Darg never merges.
- **Accounts**: calls go through `gh` with the project's own account's token (set in `GH_TOKEN` for that call; the active gh account is never switched, and a private repo seen with the wrong account answers 404). One GraphQL call per repo; details are read when picked and kept until ↻ Refresh.
- **GitLab**: GitLab repos fill the tabs they have and need `glab` installed (untested here).

## Preview

The Site section: a web view of the project's dev server, from `preview` in the project's `project.json` (see [project.json](#project-file)), else the first repo with a `dev` script in `package.json`. The server runs in its own job so it stops with the app.

## Terminal

Consoles as tabs. `Shells` finds PowerShell 7, Windows PowerShell, Git Bash, cmd and each WSL distro (but not Docker Desktop's); + Shell opens the instance's `shell`, and picking one from ▾ opens it and makes it the default. Saved commands (set in [Setup](#setup) as `Name: command` lines) show as ▶ buttons and always run in the platform's first shell (PowerShell on Windows). A line starting `[mac]` or `[windows]` is for that OS only: the other machine hides its button but keeps it when Setup saves there.

## Tools

The header's Tools button (🔧): status and start for Forge, ComfyUI, Ollama and Pinokio. Forge draws from a prompt, Ollama answers with a chat model, ComfyUI's newest images show. Start launches through the shell so the tool outlives Darg. Ollama's 14B models don't fit on the GPU while Forge holds SDXL; 7B ones do.

## Sync now

The footer's **Sync now** button, on the right, syncs the project on screen's `.darg` (cards, notes, reports, mistakes, artifacts) with its `darg` branch: it commits what changed, pulls the other machine's work in and pushes. The result goes under the status line; the button is disabled while a round runs. The API's `sync-now` does the same.

`.darg` is a git worktree on an orphan `darg` branch that only Darg touches; your code branches never carry it, and agents never run git on it. Where the branch goes: origin for a private GitHub repo; for a public one, a private `<repo>-darg` repo that Darg makes once; nowhere (committed locally only, the status line says why) when it can't tell whether the repo is private. If a round finds many files deleted that Darg didn't delete, it puts them back and says how many.

To bring a second machine in:
1. On the first machine, press Sync now and confirm. The first press moves `.darg` (and boards and notes kept outside the repo) onto the branch, may make the private repo, and pushes. Have no agents at work on that project.
2. On the second machine, pull the code and open Darg on the same project.
3. Press Sync now and confirm. Darg takes the branch from the remote and brings this machine's own `.darg` in beside it.
4. Where both machines changed the same file, both are kept (the other's copy named `<name>.mine<ext>`), so nothing is lost; settle those by hand.
5. After that, each press pulls and pushes.

## Settings

The header's 🎨 button opens it.

- **Themes**: a card per theme (Dark, Light, Girlypop), saved in `settings.json`. How themes work is in [architecture.md](architecture.md#themes).
- **Idle agents** (WOR-0291): minutes an agent may sit idle before its claude process and MCP servers are closed (default 10, 0 never), saved as `idleCloseMinutes` in `settings.json`. A closed agent stays listed as resting and carries on with its conversation when sent a message; one mid-turn, asking you something or waiting on a background task is never closed. Fettle can set it through the API's `idle-close`.
- **Phone** (AND-0002): 📱 Pair a phone shows a QR and a code; each paired phone has a Revoke button. How the phone connects is in [REMOTE.md](REMOTE.md).
- **Phone notifications** (AND-0006): ✦ New topic sets up an ntfy topic, 🔔 Send test sends one, Turn off stops them. What makes a desktop toast also goes to the phone, and a card's decision carries its options as buttons.

## Setup

The instance's projects, in two parts per project: **Shared with the repo** (name, colour, features as tick boxes, saved commands, commit rules; written to the project's [project.json](#project-file)) and **This machine** (folders, repos, boards, docs and the settings that stay in `instance.json`). Open project.json opens the file. Saving rebuilds only the projects that changed, and a shared setting you left alone is taken from the file as it is then, so a pull meanwhile isn't undone. A project's commit rules map a folder to `push`, `commit`, `ask` or `never` as `rule folder` lines; the deepest folder holding the work wins, and agents are told the rule. A folder added in Setup that holds a project.json is that project (same id); a repo of the project that isn't on this machine can be cloned from Setup.

**Agent worktrees** (under This machine): how much the agents' worktrees in `.claude/worktrees` take, and Clean up now. A card's worktree goes by itself once its last agent is finished or closed, and the rest are swept every half hour, unless one has changes not committed or commits on no other branch or remote: that one stays, listed with ⚑ and why. Folders a removal left half-deleted (a program held a file) are deleted too. Past `worktreeWarnGb` in `instance.json` (20 GB if not set, 0 never) the box and the footer warn.

### Project file

`.darg/project.json` in the project's first repo; the one place the fields are listed. Comments and trailing commas are allowed, keys Darg doesn't know are kept, and a file that can't be read is reported and left as it is.

| Field | Holds |
|---|---|
| `version` | The file's format, 1. |
| `id` | The project's id, which its agents, chats, artifact links and phone notifications use. A file with another project's id is left unread. |
| `name`, `color` | The tab's name and its colour as `#rrggbb`. |
| `features` | The sections the project uses; empty means all. |
| `commands` | Saved commands: `name`, `command`, `cwd` (relative to a repo) and an optional `os` (`windows`, `mac`; none runs everywhere). |
| `commits` | Commit rules: a repo's folder name, `docs` or `boards`, plus any path under it (`Site/public`), to `push`, `commit`, `ask` or `never`. |
| `preview` | The dev server for the Site section: `command`, `cwd` (relative to a repo) and `url`. Edited in the file; Setup shows what it holds. |
| `github` | The GitHub account the project's `gh` calls use. |
| `favourSonnet` | `true` holds the automatic model pick to the Sonnet profile: QA, rework and improve agents and any agent that would run on your own Claude settings (a flow stage with no rule) get it, a dearer rule or Otherwise is held to it, a label rule and a queue's profile still win (written only when on). |
| `repos` | Each repo's `folder` name and `remote` URL, the first holding the file. Never a path. |

`instance.json` keeps what is about this machine: each project's `id`, its repo paths in the same order, `boards`, `notes` and `docs`, and the settings not shared (`mcp`, `maxAgents`, `autoContinue`, `fullPictures`, `sync`, `plugins`), plus the instance's own tools, shell, push and remote. If both files carry a setting, `project.json` wins. The first start moves a project's settings across, keeping `instance.json.bak`; a project with no repo here keeps them in `instance.json`.

## The Darg tool

Darg serves its own API as an MCP server on the port it already listens on (47817), with one tool, `darg(command, args)`; the tool's description is the API's usage listing, so an agent sees every command and what it takes. Every agent Darg starts (cards, chats, flow stages, planners, Fettle) gets it in its `mcp/<project>.json` with the instance's token in the address, whatever is ticked on the Context page; a profile with `MCP: none` gets none. It starts no process. An `ApiError` (a 400 from the HTTP API) comes back as a tool error carrying its message. The HTTP API stays as it is for the phone and scripts.

A Claude Code terminal session in this repo gets it from `.mcp.json`, which sends the token as a bearer header so none is committed: put the contents of `<instance>/artifact-token` in the environment variable `.mcp.json` names, first (the instance folder is `%APPDATA%\Darg\home`). The address is `http://localhost:47817/mcp`; if Darg had to take another port, `DARG_API` in an agent's environment shows it.
## Fettle

The corner mascot, one Claude session for the whole instance ([architecture.md](architecture.md#fettle)).

- **Tabs**: Chat and Notifications are tabs under its header; a count pip shows when it is closed.
- **Transcript**: tool steps are single dim lines with output folded.
- **Changes**: ask for a described change ("X should do Y") and it makes a Backlog card, replying with a link to it; "just fix it" edits (WOR-0132). When you are looking at an agent it asks "New ticket" or "Amend the agent's task" first (WOR-0086).
- **Leaving a chat**: a chat left mid-turn, by + New chat or picking another, finishes its turn and replies (WOR-0157).
