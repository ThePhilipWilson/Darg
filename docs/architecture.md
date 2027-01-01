# Architecture

How Darg's parts fit together: the two projects, instances and where each project's files live, how agents run, Fettle, the API, artifacts, themes and what runs beside the app. To build and run it, see [getting-started.md](getting-started.md); for what each section does on screen, see [guide.md](guide.md).

## Two projects, one rule

- **`src/Darg.Core`**: no UI. Everything that can be tested without a window: stores for boards, notes, reports, mistakes, flows and artifacts, the agent session, the local API, git and GitHub helpers, themes and settings.
- **`src/Darg.Desktop`**: the Avalonia app, MVVM with CommunityToolkit.Mvvm. Views in `Views/`, view models in `ViewModels/`. Every project's view stays alive across tab switches, so agents and terminals keep running.
- **`src/Darg.Mobile` and `src/Darg.Android`**: the phone app. Mobile is plain net10.0 (views, view models, `DargClient`, `Connection`/`ConnectionStore`) on Core's theme keys, in `Darg.sln`; Android is the `net10.0-android` head, outside the solution. See [getting-started.md](getting-started.md#the-phone-app) and [ANDROID.md](ANDROID.md).
- **Tests**: `tests/Darg.Core.Tests` (unit) and `tests/Darg.Desktop.Tests` (integration, the real window headless). See [getting-started.md](getting-started.md#tests).

Rule of thumb: put behaviour in Core with a unit test; keep the view model thin. `ColumnWatch` and `ReportFlow` (what happens when a card moves, [cards-and-qa.md](cards-and-qa.md#reports-darg-writes-itself)) are in Core for exactly that reason, not in the view models (WOR-0102).

## Instances and projects

An instance is a data folder (`%APPDATA%\Darg\<instance>`, or `DARG_HOME`; see [getting-started.md](getting-started.md#environment-variables)). `instance.json` lists its projects and holds only what is about this machine: each project's id, the folders of its repos, boards, notes and docs here, and a few machine settings (agent cap, plugins, MCP servers, sync). A project's own settings (name, colour, features, saved commands, commit rules, `preview`, GitHub account) live in `.darg/project.json` in its first repo, so another machine that adds the folder gets the same project and the same id; [the guide](guide.md#project-file) lists the fields. All of it is edited in [Setup](guide.md#setup). The first start after this change moves each project's settings out of `instance.json` into its `project.json`, keeping the old file as `instance.json.bak` and saying what moved in the footer; a project with no repo here stays in `instance.json` until it has one. `LastProject` remembers the open tab in `last-project`, kept apart from `instance.json` so switching tabs doesn't rewrite a file people edit. Instances cannot see each other.

Beside `instance.json` the instance folder also holds: `settings.json` (theme, Optimise tokens), `usage.json` (latest usage readings), `profiles.md` (model profiles), `flows/` (shared flows), `fettle-briefing.md`, `crash.log`, `stalls.log`, `perf.log`, `dictation.log`, and the saved agents.

## Where a project's files live

- **Boards and notes**: in a third-party board app's markdown format, so that app and Obsidian see the same files. A board is a folder with `board.json` (column order, minimized lists, an `attentionColumn` flag) and `items/*.md`, one file per card with a `- **Status:**` list and sections. Boards set elsewhere (the vault's board app) stay where they are.
- **Working files in the repo** (WOR-0144): `.darg/` at the top of the project's first repo holds `reports/`, `mistakes/`, `artifacts/`, the project's `flows/`, `shown-boards`, `column-sorts`, and `tasks/` and `notes/` when Darg made them. `.darg/` is added to `.git/info/exclude` the first time it is made, so the code repo and its branches never track it. Once a project is synced it is a git worktree on an orphan `darg` branch (no code history; a `.gitattributes` of `* text=auto eol=lf` at its root) that only Darg commits, pulls and pushes, and agents never touch: `DargBranch.Attach` makes it and brings the machine's plain `.darg` in, `DargSync.Round` commits, fetches, merges and pushes it, and the footer's Sync now (API: `sync-now`) runs a round. The remote rule (`DargRemote`): no remote, commit only; a private GitHub repo, origin; a public one, only a private `<repo>-darg` made once as the project's account; a host whose visibility can't be read, nowhere. A round never commits a mass delete (over 10 files, or a whole board folder, that Darg didn't delete itself): it puts them back from the branch. A project with no repo on the machine keeps `<instance>/projects/<id>/`. Always go through `ProjectData.Root` (`ReportStore.FolderFor`, `MistakeLog.PathFor`, `ArtifactStore.Folder`, `FlowStore.ProjectFolder`), never build the path by hand. `ProjectData.Migrate` moves old folders in at start and the footer says what moved.
- **Worktrees**: agents work in worktrees, but `.darg/` is in the main checkout only. Give agents absolute paths.
- **Docs**: live in the repo's `docs/` by default (decided 2026-11-18, WOR-0123). Darg only reads docs; there is no junction back to an Obsidian vault. `ProjectDetect` prefers a repo's `docs/` over the vault's `Code/<name>`. `[[wikilinks]]` that need the vault show as missing in repos. Darg reads `instance.json` only at start, so a moved docs path needs a restart.

## Agents

An agent is a real Claude Code session run headless:

```text
claude -p --input-format stream-json --output-format stream-json --verbose --permission-prompt-tool stdio
```

`--permission-prompt-tool stdio` is the key flag. It routes permission prompts to the host as `control_request`/`can_use_tool` and it is also what makes `AskUserQuestion` exist in print mode at all. A question is answered by allowing it with `answers` (question text to label). Otherwise permissions follow the person's own Claude settings.

- **`AgentSession`** (Core): runs one. It queues what it sends (process starts and stdin writes stay off the UI thread). `AgentStore` saves agents after every turn so they survive restarts (resumed with `--resume`); `SaveLater` keeps saving off the UI thread.
- **`ChildProcesses`**: puts everything Darg starts in a Windows job object, so it dies with Darg. Dev servers start in their own job (`ChildProcesses.Group`) because a tree kill left npm's node running. The Updater starts outside the job on purpose.
- **What an agent leaves running** (WOR-0170): the copies of Darg and the Android emulators an agent started and left running end when its session does (`AgentSession.IsLeftBehind`, by exe name, with whatever those started). Nothing else it started is ended: a daemon its tools start for every session to share (claude-draw, Forge) must outlive it. `ChildProcesses.Leftovers` follows parent ids every 300 ms (checked by start time, so a reused id isn't taken for it) rather than using a job: what the Microsoft Store's pwsh starts goes into its package's job, not the caller's. A `Group` follows them the same way, as well as using its job.
- **Purpose**: every agent has one (work, qa, improve, rework, flow, chat), saved with it (older saves have none). Purpose decides things like whether 🧪 Run QA shows (WOR-0110) and whether a rework agent triggers Run QA when its card enters QA (WOR-0115); see [cards-and-qa.md](cards-and-qa.md#qa).
- **Model profiles**: every agent's job is an `AgentJob`, and `ModelProfiles` (`profiles.md`) picks its model: the first matching rule (`kind|type|label|role|project: value -> Profile`), else Haiku picks from the `Use for:` lines, else `Otherwise:`, else the person's own settings. A model or effort picked by hand meanwhile wins.
- **Optimise tokens** (WOR-0159): the header's 🍃 Optimise tokens runs every agent one model down (Fable to Opus, Opus to Sonnet, Sonnet to Haiku) at no more than medium effort, running ones from their next turn (`TokenSaver`). Turning it off puts back what each agent was given; a model or effort picked by hand is left alone.
- **Closed projects**: a closed project starts no agent. One still picking its model doesn't start, a new one isn't started, and a message doesn't resume an ended one (WOR-0131).
- **Usage limits**: "Out of usage" shows only for a real limit: a `rate_limit_event` with status `rejected`, or an errored turn whose text matches (`UsageLimit.StoppedByLimit`; a reply that merely quotes "usage limit" doesn't count) (WOR-0093).
- **Briefings**: added to every project agent through `--append-system-prompt`: `Decisions.Briefing` (questions go through AskUserQuestion, never prose), `ArtifactStore.Briefing`, the commit rule for where it works, the mistake log, `ReportStore.Rules` ([cards-and-qa.md](cards-and-qa.md#work-on)). These go on a command line, so no `<>"&|` in them. Fettle's is too long for cmd's 8191-character limit, so it is `fettle-briefing.md` in the instance folder, passed with `--append-system-prompt-file` (WOR-0138).
- **Card branches**: a card agent works on a new branch named for the card (`wor-0035`) in a worktree of its own and fast-forwards it in when done, unless the card names an existing branch (`Branch: name`, "continue on branch name", or a `branch:name` label). This is only prompt text (`CardBranch.Rules`); the agent runs all the git.
- **Several repos**: agents and consoles start in the first repo unless told otherwise (a card names its repo with `repo:Name` or a `Repo: Name` line, `ProjectConfig.RepoFor`) and every agent gets the others with `--add-dir`.

## Fettle

Fettle is the corner mascot (once called Bench): one Claude session for the whole instance with `--add-dir` for every project's boards, notes and repos, and a briefing on the file formats and the API. Its rules live in `FettleRules`; its context line `[Philip is looking at: …]` says which project, section, agent, card, column and file you are on (`MainViewModel.Where`). It can be dragged anywhere (a press moving under 6 px is a click), but only from the title and tab rows. How to use it is in [guide.md](guide.md#fettle).

The phone talks to Fettle through the API (`PhoneFettle`, AND-0007): a phone message carries the phone's own context line, a dictated one a note to read past speech-to-text slips, and the phone's chat per project keeps running whatever the desktop shows ([ANDROID.md](ANDROID.md)).

## The Darg API

`Api.cs` and `MainViewModel.Api.cs`: commands the app registers in `ArtifactServer.Api` for what isn't a file edit. `GET /api/<token>` lists them with usage lines; `POST /api/<token>/<name>` with a JSON body (or query string) runs one; an `ApiError` returns 400 with its message. Agents get the address as `DARG_API`:

```bash
curl -s -X POST "$DARG_API/cards" -d '{"project":"x"}'
```

What it covers:

- **Looking**: `projects`, `where` (what Philip is looking at), `show` (bring up a card, doc, section, agent or artifact), `overview` (column counts, working agents, newest artifacts, unread reports, per-repo branch and recent commits).
- **Cards**: `cards` and `card` (list and read across boards, joined with agents: `column` takes a name or `qa`/`attention`/`done`, `agent` is `none`/`live`/`any`), `boards`, `new-card` (answers with a ready card link), `move-card`.
- **Card work**: `work-on`, `work-all`, `run-qa`, `qa-all`, `improve-card`, `send-back`, `decide`, `to-attention` ([cards-and-qa.md](cards-and-qa.md)).
- **Agents**: `agents`, `agent`, `start-agent`, `say`, `close-agents`, `forget-agents`.
- **Flows and commands**: `flows`, `new-flow`, `run-flow`, `run-command`.
- **Reading for the phone**: `notes`, `docs`, `doc`, `reports`, `report` (read-only, AND-0008).
- **Settings**: `theme`, `optimise-tokens`.
- **Phone**: `fettle-say`, `fettle`, `fettle-answer`, `fettle-chats` (Fettle from the phone); `phones`, `phone-pair`, `phone-revoke` (pairing, PC only); `push`, `push-test` (ntfy notifications).

A new command is usable by Fettle the moment it is registered, so give it a usage line that says what it takes. `GET /api/<token>` is the full, current list. A phone reaches the API through a second, TLS server and may call only some of these commands ([REMOTE.md](REMOTE.md)).

Why it exists (WOR-0135): over 44 Fettle sessions it fumbled on making cards (4 to 6 calls each), finding the API, joining card state with agents and "why isn't this button showing", and never on notes, reports, docs, mistakes or flows. The commands above target exactly those ([decisions-and-gotchas.md](decisions-and-gotchas.md#findings)).

## Card links

`[WOR-0158](card:WOR-0158)` in any markdown Darg draws (Fettle's replies, agent transcripts, docs, reports) opens that card's panel, on the project on screen first, then any project that has it (`CardLinks`, WOR-0158). A bare id such as WOR-0158 in plain text is linked too when its prefix is one of the instance's boards'; ids in code, inside other links and lower-case branch names aren't. That is why these docs cite cards by bare full id.

## Artifacts

HTML pages agents make, kept in `<project data>/artifacts/<agent id>/`, never in Claude's cloud (work rules forbid work content in the cloud). `ArtifactServer` serves them on `http://localhost:47817/` (any free port if taken) and injects a `darg.send()` bridge: a send POSTs to a URL carrying the instance's token (`artifact-token`) and reaches the agent that made the page as a message starting "From artifact". `/file/<absolute path>` serves images only. An image review is a `*.review.json` (title, note, folder, rows of id / original / candidates) that Darg shows in its own picker (`Review.html`, embedded in Core); Send replies `id: file | note` per row, with `original` or `NEEDS PASS`. They are shown in the [Artifacts section](guide.md#artifacts).

## Themes

`Themes` in Core defines Dark, Light and Girlypop: a colour for every key in `Themes.Keys`. `ThemeManager` (Desktop) puts them in the app's resources. **Views use `{DynamicResource Key}`, never a hex or `StaticResource`.** A new colour needs a key in all three themes (a test checks they match). Code-built views read `ThemeManager.Brush(key)` and rebuild on `ThemeManager.Changed`. Post-it paper, Fettle and the terminal keep fixed colours. Avalonia's Fluent palette only takes Light/Dark keys and only a change of `Accent` reaches the controls live, so a theme can set `FluentAccent` and nothing else of Fluent's (in Girlypop, text on standard buttons and boxes stays near-black). The pick is made in [Settings](guide.md#settings); the colours' history is in [decisions-and-gotchas.md](decisions-and-gotchas.md#findings).

## Things that run beside the app

- **Usage bar** (WOR-0069): every turn's `rate_limit_event` carries `unifiedWindows` (five_hour, seven_day). `StreamParser` reads them, `AgentSession` reports them to `UsageMeter.Shared`, which keeps the latest in `usage.json`. The header bar is red from 80% and faded when the reading is over an hour old. Only Darg's own agents feed it. Beside it, `today 3h 12m` (`WorkTimer`) is Claude time since 04:00 read from claude-code-timer's timings in `~/.claude/stats/timings`, with parallel sessions merged; hidden when the timer isn't installed. Neither number has been checked against Anthropic's own usage page.
- **Notifications** (`Decisions`, WOR-0078): only an agent's question, permission ask or failed turn ping the system (WOR-0469); a finished turn goes to the notifications list only. Windows toasts carry project and agent ids; clicking one opens that agent. Darg is the only notifier now: the old Claude Code toast hooks were removed from `~/.claude` (WOR-0119).
- **Voice** (WOR-0118): dictation only, a mic button beside the Fettle box and the agent message box. It dictates at the caret and sends nothing. Two recognisers appear in the history: first Windows' offline `System.Speech` (poor accuracy untrained, [decisions-and-gotchas.md](decisions-and-gotchas.md#findings)), then local Whisper `small.en` (GPU via Vulkan, CPU fallback; the ~470 MB model downloads once to `%APPDATA%\Darg\models` on the first mic click). It doesn't use Claude Code's own voice, which needs a claude.ai login. Status goes to `dictation.log`. Stopping the mic mid-phrase drops that phrase.
- **ClaudeDraw**: the claude-draw daemon on 7331 is shared by every Claude Code session; Darg only reads its `/state`, opens the canvas and starts a blank one. ✎ Draw sends the agent a message; agents use their own plugin tools.
- **Preview and DevServer**: the [Preview section](guide.md#preview) uses a project's `preview` in its `project.json`, else the first repo whose `package.json` has a `dev` script.
