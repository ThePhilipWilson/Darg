# Agents

Detail: `docs/features/agent-protocol.md`, `running-agents.md`, `saved-agents.md`. Code: `AgentsViewModel`, `AgentSession`, `IAgentLauncher`. Never use a real claude for verification: it costs a session and is slow; the fake is the same protocol.

Launch with the fake: set `CLAUDE_PATH` to a `claude.cmd` containing `@python "<repo>\tools\perf\fake_claude.py" %*` (`verify.ps1` writes one as `<out>/claude.cmd`), `FAKE_SECONDS=1` (how long a turn takes), `FAKE_LOG=<file>` (what it was sent, one JSON line each), and `DARG_SECTION=Agents`.

| Check | Do | Should see |
|---|---|---|
| Start one | `POST start-agent {project:"verify", prompt:"hello", name:"Check"}` | Answer holds an agent id. Agents section lists `Check`; state goes working, then idle after about `FAKE_SECONDS`. |
| List | `POST agents {project:"verify"}` | Each agent: `id`, `name`, `state`, `needsYou`, `doing`, `card`. Scope to the project; `agents {}` spans every project. |
| Transcript | `POST agent {id:"<id>", last:10}` | The prompt as the first entry, then the fake's reply. |
| Message it | `POST say {id, text}` | A new turn appears in the transcript; `FAKE_LOG` gains a line. |
| Work on a card | `POST work-on {project:"verify", card:"V-0002"}` | The card moves to In Progress and an agent named `V-0002 ...` starts in the card's folder. |
| Caps | Project setting for most agents at once | Extra agents show Pending until one ends. |
| Crash signs | Instance folder | `agents.log` has session steps; no `crash.log`. |

Protocol line to keep in mind: `claude -p --input-format stream-json --output-format stream-json --verbose --include-partial-messages --permission-prompt-tool stdio`, Bash disallowed and PowerShell on, one shared console. Tests: `tools/test.ps1 -Area agents`.
