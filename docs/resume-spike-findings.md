# Resume spike: findings

What it takes for a Claude Code session to carry on from a conversation copied under another folder. The plan is `docs/design/resume-spike.md`; the runs are repeatable with `pwsh -NoProfile -File tools/resume-spike.ps1`, which logs every command and Claude's whole output to `.shots/resume-spike/<time>.log`.

## The PC (RES-0002)

Claude Code 2.1.326, Windows 11 (10.0.26300), 2026-11-29. Model Haiku.

The sample: from folder A (`.shots/resume-spike/a`) one turn that read `secret.txt` (a secret word), ran `cat big.txt` (4,000 lines, so Claude kept the output in a side folder) and wrote `note.txt`. Its conversation was `bedc01f7-….jsonl`, 692 KB, beside a side folder `bedc01f7-…/tool-results/bb29aa42a.txt` (323 KB). Folder B was `.shots/resume-spike/b-other path` (a space in it, so its key differs in more than the last letter).

Each resume asked for the secret word and the working folder.

| Copied into B's key folder | Resumed from | Exit | Knew the word | Note |
|---|---|---|---|---|
| the `.jsonl` only | B | 0 | yes | Same session id. New turns were appended to B's copy (692 → 730 KB); A's file unchanged. It named B as its working folder and noticed it had been A. |
| the `.jsonl` and its side folder | B | 0 | yes | The same as the file alone. |
| nothing (folder C, no copy under its key) | C | 1 | no | stdout, whole: `No conversation found with session ID: bedc01f7-a165-40e1-bb15-fac02fd16493` |
| (B also has a copy) | A | 0 | yes | A's own copy was used and grew; B's left as it was. |

So:
- **The `.jsonl` alone resumes.** The side folder (`tool-results/`, `subagents/`) isn't read to carry on: the conversation already holds what the model was shown. Its tool results are previews of files kept on the first machine, which the agent can't open elsewhere anyway.
- **Claude looks only under the key of the folder it runs in.** A copy under another key isn't found (the C row), and two keys holding the same id never interfere: each resume appends to the copy under its own folder's key.
- **Old paths in the history don't stop it.** The conversation's lines carry `"cwd"` with A's path (77 lines) and the resumed turns B's; the model was told B in its new environment and used it.
- **A failed resume is easy to tell:** exit code 1 before any `system`/`init` line, with `No conversation found with session ID: <id>` as the whole output.
- The conversation's first line is `{"type":"session-owner","accountUuid":…}`: it names the Claude account that made it. Both machines are signed in to the same one; the Mac run shows whether another machine minds.

### The key

Claude Code files a folder's sessions under `~/.claude/projects/<key>/` (`$CLAUDE_CONFIG_DIR/projects/` when that is set), where the key is the folder's **real** path with every UTF-16 character that isn't an ASCII letter or digit turned into `-`.

The real path, not the one it was started in: started (with .NET's `Process`, as Darg starts it) in `…\real-dir\` (trailing slash), in `d:\…\real-dir` (lower-case drive), in `D:\GitHub\thephilipwilson\…\REAL-DIR` (wrong case in the middle) and through a junction `…\link-dir` pointing at `…\real-dir`, it filed all four under `…-real-dir`, the key of `D:\GitHub\ThePhilipWilson\…\real-dir`: links resolved, every folder in its true case, no trailing separator (what Windows' `GetFinalPathNameByHandle` gives). Examples:

- `D:\GitHub\ThePhilipWilson\Darg` → `D--GitHub-ThePhilipWilson-Darg`
- `…\resume-spike\b-other path` → `…-resume-spike-b-other-path`
- `/Users/philip/GitHub/Darg` → `-Users-philip-GitHub-Darg` (by the same rule; the Mac run checks it)

**A key over 200 characters is cut to its first 200 and given `-` and a hash of the whole path:** a 220-character folder got `…yyyy-bl9e7p` (207 characters). The hash is Java's `String.hashCode` over the original path's UTF-16 characters (`h = 31*h + c`, 32-bit), its absolute value in base 36: `bl9e7p` for that path, worked out and matched. A Windows folder can't be much longer than that anyway: `claude` refused to start in a 265-character folder ("The directory name is invalid").

## The Mac (RES-0003)

Not run yet: it needs Philip at the Mac. The commands are below; paste the Results block back and the card adds them under "Results".

### Commands

**1. On the PC**, make a fresh sample (the PC's own run from 2026-11-29 is gone from `.shots`). From the repo:

```powershell
pwsh -NoProfile -File tools/resume-spike.ps1
```

The last lines give `session <id>, secret word <word>` and `A's conversation: <path>.jsonl`. Note the id and the word, and copy that `.jsonl` (the file alone is enough, per the PC run) to the Mac, e.g. to `~/Downloads/<id>.jsonl`. Folder A's own files aren't needed on the Mac.

**2. On the Mac**, in Terminal (set `SESSION` and `WORD` from step 1; `claude` signed in to the same account):

```bash
SESSION=<id from the PC>
claude --version
mkdir -p ~/spike/mac-b && cd ~/spike/mac-b
B="$(pwd -P)"                                    # the real path, as Claude resolves it
KEY="$(printf '%s' "$B" | sed 's/[^A-Za-z0-9]/-/g')"
CFG="${CLAUDE_CONFIG_DIR:-$HOME/.claude}"
echo "$B -> $KEY"                                # expect -Users-<you>-spike-mac-b
mkdir -p "$CFG/projects/$KEY"
cp ~/Downloads/$SESSION.jsonl "$CFG/projects/$KEY/"
ls -l "$CFG/projects/$KEY"
claude -p --model haiku --output-format json --resume "$SESSION" \
  'What was the secret word you read earlier? What is your current working directory? Did you try, or want to try, any D: path from your history? Answer in three short lines.'
echo "exit $?"
ls -l "$CFG/projects/$KEY"                       # did the copy grow?
# A second look at the old paths: ask it to read the note it wrote on the PC.
claude -p --model haiku --output-format json --resume "$SESSION" \
  'Read note.txt in your working directory and tell me what it says. Say which path you opened.'
echo "exit $?"
```

The output is JSON; the answer is its `result` field.

### Results (Philip to paste)

```text
Claude Code version on the Mac:
macOS version:
Key printed for the Mac folder:
Resume worked (exit code, same session id?):
Knew the secret word (yes/no):
What it said its working folder is:
Did it try or mention D: paths (what, and what happened):
The note.txt question: what it did and what it answered:
Did the copy grow (before/after bytes):
Anything else (errors, account warnings):
```

## For the agents feature (from the PC run; RES-0004 states the rule once the Mac has run)

- Copy `<key of the agent's Cwd>/<session id>.jsonl` only; the side folder isn't needed to resume.
- Before `--resume`, put the copy under the key of the folder the agent runs in on this machine, worked out from its real path; any other key is invisible to Claude.
- Treat exit 1 with `No conversation found with session ID` (and no `init`) as "no conversation here": the fresh-from-transcript fallback.

AGE-0005 built the copy on these (`SessionCarry` in Core).
