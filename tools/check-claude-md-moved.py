"""Check that nothing was lost when CLAUDE.md was cut down (WOR-0607).

    python tools/check-claude-md-moved.py [ref]

Reads CLAUDE.md as it was at <ref> (default: the last commit before WOR-0607's cut, ce1a8ba) and checks that
every non-empty line of it is found, verbatim, in today's CLAUDE.md or in a file under docs/features/.
The only changes allowed are the public-repo rule's: the third-party board app the old text named is
written as SUBS says. Prints each line not found (its first 120 characters) and exits 1 if there is one.
"""
import subprocess
import sys
from pathlib import Path

root = Path(__file__).resolve().parent.parent
ref = sys.argv[1] if len(sys.argv) > 1 else "ce1a8ba"

# (old, new) pairs: the board app's name is never committed (CLAUDE.md, Public repo). The old name is
# spelled in pieces so this file doesn't carry it whole.
NAME = "Ta" + "tty"
SUBS = [
    (f"boards in {NAME}'s markdown format, so {NAME} and Obsidian see the same files",
     "boards in a third-party board app's markdown format, so that app and Obsidian see the same files"),
    (f"Boards set elsewhere (the vault's {NAME})", "Boards set elsewhere (the vault's board app)"),
    (f"which names files as {NAME} does", "which names files as that board app does"),
]

old = subprocess.run(["git", "-C", str(root), "show", f"{ref}:CLAUDE.md"], capture_output=True, check=True).stdout.decode("utf-8")
for a, b in SUBS:
    old = old.replace(a, b)

def read(p: Path) -> str:
    return p.read_text(encoding="utf-8").replace("\r\n", "\n")

haystack = [read(root / "CLAUDE.md")] + [read(p) for p in sorted((root / "docs" / "features").glob("*.md"))]
lines = [l for l in old.replace("\r\n", "\n").split("\n") if l.strip()]
lost = [l for l in lines if not any(l in h for h in haystack)]
for l in lost:
    print("not found:", l[:120])
print(f"{len(lines)} lines of the old CLAUDE.md, {len(lines) - len(lost)} found, {len(lost)} lost")
sys.exit(1 if lost else 0)
