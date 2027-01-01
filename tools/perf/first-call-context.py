"""What each Claude Code session's first model call cost in context (WOR-0607).

Reads the session transcripts Claude Code keeps under <config>/projects/<key>/<session>.jsonl
(config: CLAUDE_CONFIG_DIR, else ~/.claude), takes the first assistant line's `message.usage` in
each, and prints the median cache write (`cache_creation_input_tokens`), cache read and whole input
of the first call.

    python tools/perf/first-call-context.py [--match Darg] [--since 2026-12-26] [--until 2026-12-31]
                                            [--sessions id,id,...] [--list]

--match is a substring of the project key (the folder name under projects/; a worktree's key holds
its repo's), --since / --until filter by the session's first line's timestamp (UTC date, inclusive),
--sessions picks sessions by id.
"""
import argparse
import json
import os
import statistics
import sys
from pathlib import Path


def first_usage(path: Path):
    started = None
    with path.open(encoding="utf-8", errors="replace") as f:
        for line in f:
            try:
                row = json.loads(line)
            except ValueError:
                continue
            started = started or row.get("timestamp")
            msg = row.get("message")
            if row.get("type") == "assistant" and isinstance(msg, dict) and isinstance(msg.get("usage"), dict):
                return started, row.get("timestamp"), msg["usage"]
    return started, None, None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--match", default="Darg")
    ap.add_argument("--since")
    ap.add_argument("--until")
    ap.add_argument("--sessions")
    ap.add_argument("--list", action="store_true")
    a = ap.parse_args()
    config = Path(os.environ.get("CLAUDE_CONFIG_DIR") or Path.home() / ".claude")
    wanted = set(a.sessions.split(",")) if a.sessions else None
    rows = []
    for key in sorted((config / "projects").iterdir()):
        if not key.is_dir() or a.match.lower() not in key.name.lower():
            continue
        for path in key.glob("*.jsonl"):
            if wanted and path.stem not in wanted:
                continue
            started, _, usage = first_usage(path)
            if usage is None or not started:
                continue
            day = started[:10]
            if (a.since and day < a.since) or (a.until and day > a.until):
                continue
            write = usage.get("cache_creation_input_tokens", 0) or 0
            read = usage.get("cache_read_input_tokens", 0) or 0
            fresh = usage.get("input_tokens", 0) or 0
            rows.append((started, path.stem, write, read, write + read + fresh))
    if not rows:
        print("no sessions matched")
        return 1
    rows.sort()
    if a.list:
        for r in rows:
            print(f"{r[0]}  {r[1]}  write {r[2]:>7}  read {r[3]:>7}  input {r[4]:>7}")
    med = lambda i: statistics.median(r[i] for r in rows)
    print(f"sessions {len(rows)}: median first-call cache write {med(2):.0f}, cache read {med(3):.0f}, whole input {med(4):.0f}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
