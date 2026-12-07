"""A stand-in for the gh CLI, for the integration tests of the GitHub page (WOR-0151). Darg runs it when
GH_PATH names it (the tests point GH_PATH at a .cmd that runs this). It answers the calls the page makes for
one made-up repo, example-studio/proj: a GraphQL repo query, a pull request, an issue, workflow runs, a
failed run's jobs, annotations and log, a commit, notifications, marking one read, and its visibility.

FAKE_GH_LOG   a file: each call's arguments are appended to it as a JSON line
FAKE_GH_VISIBILITY   what `gh repo view --json visibility` answers (PRIVATE when not set)
FAKE_GH_REPOS   a JSON file of the repos GitHub has, {"owner/name": {"visibility": "PUBLIC"}} (DAR-0003's darg remote):
                `repo view` answers from it (one not there is GitHub's "Could not resolve to a Repository", one whose
                visibility is ERROR a server error, ERROR_ONCE a server error this once and PRIVATE from then on, as a gh
                failing on a loaded machine), and `repo create` adds to it, keeping the GH_TOKEN it was made with
                (refused when the repo is there already); FAKE_GH_VISIBILITY is then not read
FAKE_GH_CLONES   a JSON file of what `gh repo clone owner/name target` clones (PER-0004): {"owner/name": {"from": "<a folder
                or URL git clones>", "token": "<the GH_TOKEN it needs>"}}. A repo not there, or a call with another token (the
                wrong account: a private repo seen so answers 404), is GitHub's "Could not resolve to a Repository". Each call
                (repo, GH_TOKEN, cwd, target) is appended as a JSON line to FAKE_GH_CLONES + ".calls"
FAKE_GH_NO_LOGIN   when set, `gh auth token` finds no login (gh not signed in to the account)
FAKE_GH_HOLD   a file: while it exists, every call other than `auth token` waits (up to 60 s) before answering, as a gh
                slow on a loaded machine (WOR-0365: a read still running as the window closes)
FAKE_GH_DIES   a file holding a number n: the next n calls other than `auth token` die before they run, as Windows' 0xC0000142
                on a machine short of memory (WOR-0382), logging nothing and counting it down
FAKE_GH_DIES_TOKEN   the same for `auth token` calls
"""
import json, os, re, sys, time

args = sys.argv[1:]

def dies(env):
    count_file = os.environ.get(env)
    if not count_file or not os.path.exists(count_file):
        return
    with open(count_file, encoding="utf-8") as f:
        left = int(f.read().strip() or "0")
    if left > 0:
        with open(count_file, "w", encoding="utf-8") as f:
            f.write(str(left - 1))
        os._exit(-1073741502)  # 0xC0000142, said nothing

dies("FAKE_GH_DIES_TOKEN" if sys.argv[1:3] == ["auth", "token"] else "FAKE_GH_DIES")

def write_repos(path, repos):
    # through a temp file and a rename, so a call killed mid-write (WOR-0382) leaves the old file, never an empty one
    tmp = f"{path}.{os.getpid()}.tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(repos, f)
    os.replace(tmp, path)

log_file = os.environ.get("FAKE_GH_LOG")
if log_file:
    with open(log_file, "a", encoding="utf-8") as f:
        f.write(json.dumps(args) + "\n")

def out(o):
    sys.stdout.write(json.dumps(o) if not isinstance(o, str) else o)
    sys.exit(0)

def fail(msg):
    sys.stderr.write(msg + "\n")
    sys.exit(1)

if args[:2] == ["auth", "token"]:
    if os.environ.get("FAKE_GH_NO_LOGIN"):
        fail("no oauth token found for github.com")
    # a token per account, so a test can tell which one a call was made as
    user = args[args.index("--user") + 1] if "--user" in args and (os.environ.get("FAKE_GH_REPOS") or os.environ.get("FAKE_GH_CLONES")) else None
    out(f"fake-token-{user}" if user else "fake-token")

hold_file = os.environ.get("FAKE_GH_HOLD")
if hold_file:
    held_until = time.time() + 60
    while os.path.exists(hold_file) and time.time() < held_until:
        time.sleep(0.05)
if args[:2] == ["auth", "status"]:
    out("")
# a clone (PER-0004): from the folder the test names, only for the token it names
clones_file = os.environ.get("FAKE_GH_CLONES")
if clones_file and args[:2] == ["repo", "clone"]:
    import subprocess
    with open(clones_file, encoding="utf-8") as f:
        clones = json.load(f)
    name = args[2]
    target = args[3] if len(args) > 3 else name.split("/")[-1]
    token = os.environ.get("GH_TOKEN", "")
    with open(clones_file + ".calls", "a", encoding="utf-8") as f:
        f.write(json.dumps({"repo": name, "token": token, "cwd": os.getcwd(), "target": target}) + "\n")
    want = clones.get(name)
    if want is None or (want.get("token") and want["token"] != token):
        fail(f"GraphQL: Could not resolve to a Repository with the name '{name}'. (repository)")
    sys.exit(subprocess.run(["git", "clone", "-q", "--", want["from"], target]).returncode)

# the repos GitHub has (DAR-0003): read, and made by `repo create`
repos_file = os.environ.get("FAKE_GH_REPOS")
if repos_file and args[:2] in (["repo", "view"], ["repo", "create"]):
    with open(repos_file, encoding="utf-8") as f:
        repos = json.load(f)
    name = args[2]
    if args[1] == "view":
        if name not in repos:
            fail(f"GraphQL: Could not resolve to a Repository with the name '{name}'. (repository)")
        if repos[name]["visibility"] == "ERROR":
            fail("HTTP 502: Bad Gateway (https://api.github.com/graphql)")
        if repos[name]["visibility"] == "ERROR_ONCE":
            repos[name]["visibility"] = "PRIVATE"
            write_repos(repos_file, repos)
            fail("HTTP 502: Bad Gateway (https://api.github.com/graphql)")
        out(repos[name]["visibility"])
    if name in repos:
        fail("GraphQL: Name already exists on this account (createRepository)")
    visibility = "PRIVATE" if "--private" in args else "INTERNAL" if "--internal" in args else "PUBLIC"
    repos[name] = {"visibility": visibility, "token": os.environ.get("GH_TOKEN", "")}
    write_repos(repos_file, repos)
    out(f"https://github.com/{name}\n")
# a repo's visibility (AGE-0008's card branch push): FAKE_GH_VISIBILITY, else private
if args[:2] == ["repo", "view"] and "visibility" in args:
    out(os.environ.get("FAKE_GH_VISIBILITY", "PRIVATE"))
if not args or args[0] != "api":
    fail("fake gh: unknown command " + " ".join(args))

RUNS = [
    {"id": 902, "name": "CI", "display_title": "Count the coins right", "event": "push", "status": "completed", "conclusion": "failure",
     "head_branch": "main", "head_sha": "c0ffee1234567", "run_number": 12, "html_url": "https://github.com/example-studio/proj/actions/runs/902",
     "run_started_at": "2026-11-19T10:00:00Z", "updated_at": "2026-11-19T10:04:10Z"},
    {"id": 901, "name": "CI", "display_title": "First", "event": "push", "status": "completed", "conclusion": "success",
     "head_branch": "main", "head_sha": "abc1234567890", "run_number": 11, "html_url": "https://github.com/example-studio/proj/actions/runs/901",
     "run_started_at": "2026-11-18T10:00:00Z", "updated_at": "2026-11-18T10:03:00Z"},
]

def commit(oid, head, state, date):
    return {"oid": oid, "messageHeadline": head, "messageBody": "", "committedDate": date, "url": f"https://github.com/example-studio/proj/commit/{oid}",
            "author": {"name": "Pat", "user": {"login": "pat"}}, "statusCheckRollup": {"state": state}}

REPO = {"repository": {
    "description": "A throwaway repo for Darg's tests", "url": "https://github.com/example-studio/proj", "isPrivate": True,
    "defaultBranchRef": {"name": "main", "target": {"history": {"nodes": [
        commit("c0ffee1234567", "Count the coins right", "FAILURE", "2026-11-19T09:59:00Z"),
        commit("abc1234567890", "First", "SUCCESS", "2026-11-18T09:59:00Z")]}}},
    "pullRequests": {"totalCount": 1, "nodes": [{"number": 7, "title": "Shiny new coin art", "url": "https://github.com/example-studio/proj/pull/7",
        "body": "<!-- What does this change? -->\nSwaps the placeholder coins for **painted** ones.", "isDraft": False, "updatedAt": "2026-11-19T08:00:00Z", "headRefName": "coin-art", "baseRefName": "main", "additions": 40, "deletions": 3,
        "reviewDecision": "CHANGES_REQUESTED", "author": {"login": "sam"}, "labels": {"nodes": [{"name": "art"}]}, "comments": {"totalCount": 2},
        "assignees": {"nodes": []}, "commits": {"nodes": [{"commit": {"statusCheckRollup": {"state": "SUCCESS"}}}]}}]},
    "issues": {"totalCount": 1, "nodes": [{"number": 3, "title": "Coins vanish on reload", "url": "https://github.com/example-studio/proj/issues/3",
        "body": "<!-- Steps, then what you saw -->\nSave, reload: the purse is empty.", "updatedAt": "2026-11-19T07:00:00Z", "author": {"login": "kim"}, "labels": {"nodes": [{"name": "bug"}]}, "comments": {"totalCount": 1},
        "assignees": {"nodes": [{"login": "pat"}]}}]},
    "releases": {"totalCount": 1, "nodes": [{"tagName": "v0.1", "name": "First playable", "url": "https://github.com/example-studio/proj/releases/tag/v0.1",
        "isDraft": False, "isPrerelease": True, "publishedAt": "2026-11-10T12:00:00Z", "createdAt": "2026-11-10T12:00:00Z", "author": {"login": "pat"},
        "description": "## What's in it\n\n- coins\n- a shop", "releaseAssets": {"nodes": [{"name": "proj-win.zip", "downloadCount": 5, "size": 3145728,
        "downloadUrl": "https://github.com/example-studio/proj/releases/download/v0.1/proj-win.zip"}]}}]},
    "refs": {"totalCount": 2, "nodes": [
        {"name": "coin-art", "target": commit("d00d1234567", "Coin art", "SUCCESS", "2026-11-19T08:00:00Z"), "associatedPullRequests": {"nodes": [{"number": 7}]}},
        {"name": "main", "target": commit("c0ffee1234567", "Count the coins right", "FAILURE", "2026-11-19T09:59:00Z"), "associatedPullRequests": {"nodes": []}}]},
}}

PULL = {"repository": {"pullRequest": {"number": 7, "title": "Shiny new coin art", "url": "https://github.com/example-studio/proj/pull/7",
    "body": "<!-- What does this change? Delete this line. -->\nSwaps the placeholder coins for **painted** ones.", "state": "OPEN", "isDraft": False, "createdAt": "2026-11-18T08:00:00Z",
    "headRefName": "coin-art", "baseRefName": "main", "additions": 40, "deletions": 3, "changedFiles": 2, "reviewDecision": "CHANGES_REQUESTED",
    "mergeable": "MERGEABLE", "author": {"login": "sam"}, "labels": {"nodes": [{"name": "art"}]},
    "files": {"nodes": [{"path": "art/coin.png", "additions": 0, "deletions": 0, "changeType": "MODIFIED"},
                        {"path": "src/Coins.cs", "additions": 40, "deletions": 3, "changeType": "MODIFIED"}]},
    "commits": {"nodes": [{"commit": {"statusCheckRollup": {"state": "SUCCESS", "contexts": {"nodes": [
        {"__typename": "CheckRun", "name": "build", "conclusion": "SUCCESS", "status": "COMPLETED", "detailsUrl": "https://github.com/example-studio/proj/runs/1"}]}}}}]},
    "comments": {"nodes": [{"author": {"login": "pat"}, "body": "Lovely shine on these.", "createdAt": "2026-11-18T09:00:00Z", "url": ""}]},
    "reviews": {"nodes": [{"author": {"login": "kim"}, "body": "The gold is too orange.", "state": "CHANGES_REQUESTED", "submittedAt": "2026-11-18T10:00:00Z",
        "url": "", "comments": {"nodes": [{"path": "src/Coins.cs", "line": 12, "originalLine": 12, "body": "Off by one here", "createdAt": "2026-11-18T10:00:00Z",
        "author": {"login": "kim"}}]}}]}}}}

ISSUE = {"repository": {"issue": {"number": 3, "title": "Coins vanish on reload", "url": "https://github.com/example-studio/proj/issues/3",
    "body": "Save, reload: the purse is empty.", "state": "OPEN", "createdAt": "2026-11-17T07:00:00Z", "author": {"login": "kim"},
    "labels": {"nodes": [{"name": "bug"}]}, "assignees": {"nodes": [{"login": "pat"}]},
    "comments": {"nodes": [{"author": {"login": "pat"}, "body": "Seen it too, on the second slot only.", "createdAt": "2026-11-18T07:00:00Z", "url": ""}]}}}}

JOBS = {"jobs": [{"id": 5001, "name": "test", "status": "completed", "conclusion": "failure",
    "started_at": "2026-11-19T10:00:05Z", "completed_at": "2026-11-19T10:04:05Z", "steps": [
        {"number": 1, "name": "Set up job", "status": "completed", "conclusion": "success", "started_at": "2026-11-19T10:00:05Z", "completed_at": "2026-11-19T10:00:09Z"},
        {"number": 2, "name": "Run tests", "status": "completed", "conclusion": "failure", "started_at": "2026-11-19T10:00:09Z", "completed_at": "2026-11-19T10:04:00Z"},
        {"number": 3, "name": "Upload results", "status": "completed", "conclusion": "skipped", "started_at": None, "completed_at": None}]}]}

ANNOTATIONS = [{"path": ".github", "start_line": 0, "annotation_level": "failure", "title": "", "message": "Process completed with exit code 1."}]

LOG = "\n".join(
    ["2026-11-19T10:00:05.0000000Z ##[group]Run dotnet test"] +
    [f"2026-11-19T10:01:{i:02d}.0000000Z   Passed Proj.Tests.Case{i}" for i in range(40)] +
    ["2026-11-19T10:02:00.0000000Z   Failed Proj.Tests.Coins_add_up [12 ms]",
     "2026-11-19T10:02:00.1000000Z   Expected: 10",
     "2026-11-19T10:02:00.2000000Z   Actual:   9"] +
    [f"2026-11-19T10:03:{i:02d}.0000000Z   Passed Proj.Tests.Later{i}" for i in range(30)] +
    # dotnet pads its summaries: a passing project's "Failed:     0" isn't a failure
    ["2026-11-19T10:04:00.0000000Z Failed!  - Failed:     1, Passed:    70, Skipped:     0, Total:    71, Duration: 1 s - Proj.Tests.dll (net8.0)",
     "2026-11-19T10:04:00.1000000Z   Proj.Shop.Tests -> /home/runner/work/proj/proj/Shop.Tests/bin/Release/net8.0/Proj.Shop.Tests.dll",
     "2026-11-19T10:04:00.2000000Z Test run for /home/runner/work/proj/proj/Shop.Tests/bin/Release/net8.0/Proj.Shop.Tests.dll (.NETCoreApp,Version=v8.0)",
     "2026-11-19T10:04:00.3000000Z ",
     "2026-11-19T10:04:00.4000000Z Passed!  - Failed:     0, Passed:    12, Skipped:     0, Total:    12, Duration: 90 ms - Proj.Shop.Tests.dll (net8.0)",
     "2026-11-19T10:04:00.5000000Z ##[error]Process completed with exit code 1."])

COMMIT = {"sha": "c0ffee1234567", "html_url": "https://github.com/example-studio/proj/commit/c0ffee1234567",
    "commit": {"message": "Count the coins right\n\nThe purse rounded down.", "author": {"name": "Pat", "date": "2026-11-19T09:59:00Z"}},
    "author": {"login": "pat"}, "stats": {"additions": 2, "deletions": 1},
    "files": [{"filename": "src/Coins.cs", "status": "modified", "additions": 2, "deletions": 1, "patch": "@@ -1,3 +1,4 @@\n class Coins\n-  int n;\n+  long n;\n+  // the purse"}]}

NOTICES = [{"id": "77", "unread": True, "reason": "ci_activity", "updated_at": "2026-11-19T10:04:20Z",
            "subject": {"title": "CI workflow run failed for main branch", "url": None, "type": "CheckSuite"}},
           {"id": "78", "unread": False, "reason": "review_requested", "updated_at": "2026-11-18T08:00:00Z",
            "subject": {"title": "Shiny new coin art", "url": "https://api.github.com/repos/example-studio/proj/pulls/7", "type": "PullRequest"}}]

if args[1] == "graphql":
    query = next((a[len("query="):] for a in args if a.startswith("query=")), "")
    if "pullRequest(number" in query:
        out({"data": PULL})
    if "issue(number" in query:
        out({"data": ISSUE})
    # each repo says which it is, so a project with two can tell them apart
    name = next((a[len("name="):] for a in args if a.startswith("name=")), "proj")
    repo = json.loads(json.dumps(REPO).replace("A throwaway repo for Darg's tests", f"A throwaway repo for Darg's tests: {name}"))["repository"]
    # as GitHub does, give only the fields asked for: a list query that stops asking for body gets none
    for kind, ends in (("pullRequests", "issues("), ("issues", "releases(")):
        part = query[query.find(kind + "("):query.find(ends)]
        if " body " not in part:
            for n in repo[kind]["nodes"]:
                n.pop("body", None)
    out({"data": {"repository": repo}})

if "-X" in args and "PATCH" in args:
    out("")

path = args[-1]
routes = [
    (r"actions/runs\?", {"total_count": len(RUNS), "workflow_runs": RUNS}),
    (r"actions/runs/\d+/jobs", JOBS),
    (r"check-runs/\d+/annotations", ANNOTATIONS),
    (r"actions/jobs/\d+/logs", LOG),
    (r"commits/[0-9a-f]+/check-runs", {"check_runs": [{"name": "test", "status": "completed", "conclusion": "failure", "html_url": "https://github.com/example-studio/proj/runs/5001"}]}),
    (r"commits/[0-9a-f]+$", COMMIT),
    (r"notifications", NOTICES),
]
for pattern, answer in routes:
    if re.search(pattern, path):
        out(answer)
fail("gh: Not Found (HTTP 404)")
