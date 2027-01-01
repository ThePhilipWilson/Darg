"""A stand-in for claude in stream-json mode, for load-testing Darg (WOR-0076).

FAKE_RATE     tool calls per second per agent (default 5); each is a text, a tool_use and a tool_result
FAKE_SECONDS  how long a turn streams (default 60)
FAKE_HOLD     a file: a turn goes on while it exists (up to FAKE_SECONDS) and ends at its next step once it's gone, so a
              test holds an agent mid-turn exactly as long as it needs instead of waiting out a fixed turn (WOR-0226);
              a turn that starts with the file gone ends after one step
FAKE_RESULT   characters in each tool result (default 4000)
FAKE_TOUCH    1: rewrite the agent's card file every FAKE_TOUCH_EVERY seconds (default 10), as agents edit cards
FAKE_STREAM_CHUNK  characters in each streamed piece of text (default 12) when started with --include-partial-messages,
              which streams each reply's text as stream_event deltas before the whole message, as the CLI does (WOR-0234);
              FAKE_STREAM_OFF=1 streams nothing, as before, so a load test can compare the two
FAKE_REPLY    how long each step's text is: "looking at the code " this many times (default 15), for long replies
FAKE_LOG      a file: each start (its args and folder), each message it is sent, each control request but initialize
              (set_model, apply_flag_settings...) and each one-shot question is appended to it as a JSON line, for the
              integration tests (WOR-0127) to check what an agent was given
FAKE_NO_SESSION  1 / result, exit or turn: refuse every --resume, as Claude Code does for a conversation it hasn't got
              (AGE-0002; the shapes are described where it's read), logging "refused"; missing: refuse (as result does)
              only a --resume whose conversation file isn't under this folder's key, as the real CLI decides (AGE-0009)
FAKE_RESUME_NOTICE  1: a --resume first reports a background task left over from the process before as stopped, as
              Claude Code 2.1.326 did on 2026-12-01 (WOR-0259): an init line, then a result line with num_turns 0, no API
              time and origin {"kind": "task-notification"}, before it reads the message it was resumed with
FAKE_DIE_ON_START <file>  while the file exists, a session start (not a one-shot question) deletes it and exits with
              0xC0000142 having read and written nothing, as Windows ends a process whose DLLs failed to load on a machine
              short of memory (WOR-0416), logging "died"; so the first start dies and the next runs
FAKE_PICK_SECONDS  a model pick's question (WOR-0233) waits this long before it answers, then logs "answer", so a
              test can see what an agent did while its model was being picked
FAKE_PICK_HOLD  a file: a model pick's question waits while it exists (up to 5 minutes), then logs "answer", so a test
              holds the pick until it has seen what it needs (WOR-0411: on a loaded machine a 2 s hold ran out before
              the claude started meanwhile had even logged its start)
FAKE_START_SECONDS  a session waits this long before it logs "start" or reads anything, as python starting on a paging
              machine did (WOR-0387: over 30 s), so a test can check its waits allow for it

A message can steer the turn (AND-0007), for tests of what Fettle does:
FAKE_ASK      asks an AskUserQuestion ("Which board?": Main or Elsewhere) before the work, waits for the answer and
              logs it as "answered"
FAKE_PERMIT   asks to use Bash ("echo fake") before the work, waits for Allow or Deny and logs it as "permitted"
              (AND-0010)
FAKE_QUIET <file>  says nothing while the file exists (up to 2 minutes) before the work (WOR-0466)
FAKE_CARD <project>: <title>   calls the Darg API's new-card ($DARG_API) as Fettle does, and replies with its link
FAKE_SPAWN <file>  leaves a process running as agents leave an emulator (WOR-0170): pwsh's Start-Process starts a
              hidden Windows PowerShell sleeping 10 minutes and exits, so nothing alive has it as a child; its id goes in
              the file (not a ping: DevServerTests counts those)
FAKE_PLAN     writes a small plan to the message's "Plan file: <path>" line, as the planner does (WOR-0176): FAKE_OLD
              in its Goals and its Design, and the prompt's "parent: <plan>" line in its properties if it has one (WOR-0179)
FAKE_REWRITE  replaces FAKE_OLD with FAKE_NEW all through the message's plan file, as a planner asked to change one
              part might tidy the rest too
FAKE_ADDQ     adds a question right after the one that has "the slow one." in the message's plan file
FAKE_STREAM <file>  streams "Streaming reply, part one." as deltas, waits (up to 60 s) for the file to exist, then
              streams " Part two." and sends the whole message (WOR-0234), so a test can see the reply half-written
Each turn's messages are appended to a conversation file under $CLAUDE_CONFIG_DIR/projects/<key of the folder>/
<session>.jsonl, keyed as the real CLI keys it (AGE-0005, docs/resume-spike-findings.md), before its result line; with
no CLAUDE_CONFIG_DIR nothing is written (the real ~/.claude is left alone). A start logs that file's size as
"conversation" (null: none), so a test sees what a resume found.

FAKE_IMAGE <file>  a screenshot tool (mcp__fake__screenshot) sends the file back as image bytes, as an MCP tool's image
              content comes (AGE-0004)
FAKE_SHOW <file>   a Bash step prints "Saved <file>", as a script that saves a picture does (AGE-0004)
FAKE_READ <file>   a Read step of the file, as an agent looking at a picture does (AGE-0004), its result the file's
              bytes as an image block, as the real CLI's is; a step for each FAKE_READ in the message
FAKE_VERDICT PASS|FAIL  ends every turn of this process from then on with a "VERDICT: PASS" (or FAIL) line, as a flow's
              checking stage does (WOR-0253); the card's description carries it, so a flow's every stage sees it and only
              a checker's counts
FAKE_LIMIT <seconds>  the turn stops on the usage limit, as the real CLI's does: a rate_limit_event with status
              rejected and resetsAt that many seconds from now (negative: already past), then a failed result whose text
              says the 5-hour limit was hit (WOR-0271), logged as "limit"; a later turn without it works as normal
FAKE_REWORD   rewords an option in the plan file's Questions ("the slow one." to "the slow one, reworded."), as a
              planner asked about another part might touch the part the person is answering in
FAKE_BACKGROUND <file>  starts a background task (Bash with run_in_background, as a Monitor on a detached job is) that
              runs while the file exists, and ends the turn; once the file is gone the task ends and a turn starts by
              itself, as the real CLI's does (measured on 2.1.326, WOR-0255): background_tasks_changed lists the live
              tasks, empty once the last ends. That turn ends saying it waits on the task, with no VERDICT line even
              under FAKE_VERDICT: the verdict comes on the turn the task's end starts

Every result line carries modelUsage as the real CLI's does (WOR-0249): totals per model, counted from the
process's start, the model it runs on ("claude-fake", or --model's) growing by 1000 input, 200 output, 5000 cache read,
800 cache write tokens and $0.01 a turn. A --resume carries totals on, every model's, as the real CLI's does (measured
on 2.1.326): from the conversation file's last "cost-state" line, which is written only when the process exits cleanly
(its stdin closed), so a process killed (Darg closing, a crash) leaves none and the next resume carries on from an older
one, or from nothing.
"""
import base64, json, os, re, subprocess, sys, threading, time

args = sys.argv[1:]
# `claude auth status|login` (WOR-0456): the sign-in state is the text of the file FAKE_AUTH names ("in", else signed out).
# status prints the real CLI's JSON (signed out: loggedIn false, exit 1); login signs in and exits 0
if args[:1] == ["auth"]:
    state_file = os.environ.get("FAKE_AUTH")
    signed = bool(state_file) and os.path.exists(state_file) and open(state_file).read().strip() == "in"
    if args[1:2] == ["login"]:
        if state_file:
            open(state_file, "w").write("in")
        sys.exit(0)
    if signed:
        print(json.dumps(dict(loggedIn=True, authMethod="claude.ai", email="fake@example.com", subscriptionType="max", planTier="max_5x")))
        sys.exit(0)
    print(json.dumps(dict(loggedIn=False, authMethod="none", apiProvider="firstParty")))
    sys.exit(1)
lock = threading.Lock()
# the process's token totals, as a result line's modelUsage reports them (WOR-0249)
usage_model = args[args.index("--model") + 1] if "--model" in args and args.index("--model") + 1 < len(args) else "claude-fake"
# per model, as the real CLI keeps them: a resume on another model reports the earlier model's totals too
totals = {}
log_file = os.environ.get("FAKE_LOG")

def log(kind, **fields):
    if not log_file:
        return
    line = json.dumps(dict(kind=kind, pid=os.getpid(), **fields)) + "\n"
    # several fakes (an agent and a model pick) write the log at once. Append mode on Windows seeks to the end and
    # then writes, so two processes' lines overwrote each other: a chat's "start" lost its head to the title
    # question's "ask" and a test waited 30 s for it (WOR-0158). A lock folder (mkdir is atomic) takes turns
    # across processes; one left by a fake killed mid-write is ignored after 2 s. Windows also refuses an open for
    # a moment while another has the file: retry, and never let the log take the fake down with it.
    with lock:
        held = False
        for _ in range(100):
            try:
                os.mkdir(log_file + ".lock")
                held = True
                break
            except FileExistsError:
                time.sleep(0.02)
            except OSError:
                break
        else:
            # 2 s with no turn: the holder died mid-write. Clear its lock so later lines don't wait 2 s each too.
            try:
                os.rmdir(log_file + ".lock")
                os.mkdir(log_file + ".lock")
                held = True
            except OSError:
                pass
        try:
            for _ in range(100):
                try:
                    with open(log_file, "a", encoding="utf-8") as f:
                        f.write(line)
                    return
                except OSError:
                    time.sleep(0.02)
        finally:
            if held:
                try: os.rmdir(log_file + ".lock")
                except OSError: pass

def emit(o):
    with lock:
        sys.stdout.write(json.dumps(o) + "\n")
        sys.stdout.flush()

partial = "--include-partial-messages" in args and os.environ.get("FAKE_STREAM_OFF") != "1"  # off: as before WOR-0234, to compare
chunk = int(os.environ.get("FAKE_STREAM_CHUNK", "12"))
reply = int(os.environ.get("FAKE_REPLY", "15"))  # each step's text: "looking at the code " this many times
said = 0

def stream(mid, text, spread=0.0):
    """text as the CLI streams it: content_block_delta lines of a few characters, spread over `spread` seconds"""
    pieces = [text[i:i + chunk] for i in range(0, len(text), chunk)]
    for p in pieces:
        emit({"type": "stream_event", "event": {"type": "content_block_delta", "index": 0, "delta": {"type": "text_delta", "text": p}},
              "session_id": sid, "parent_tool_use_id": None, "api_message_id": mid})
        if spread: time.sleep(spread / len(pieces))

def say(text, spread=0.0, hold=None):
    """a reply: streamed first when started with --include-partial-messages, then the whole message, as the CLI sends it.
    hold: a file to wait for halfway, at the | in text (FAKE_STREAM)"""
    global said
    said += 1
    mid = "msg_fake_%d_%d" % (os.getpid(), said)
    if partial:
        emit({"type": "stream_event", "event": {"type": "message_start", "message": {"id": mid, "role": "assistant", "content": []}},
              "session_id": sid, "parent_tool_use_id": None, "api_message_id": mid})
        emit({"type": "stream_event", "event": {"type": "content_block_start", "index": 0, "content_block": {"type": "text", "text": ""}},
              "session_id": sid, "parent_tool_use_id": None, "api_message_id": mid})
        if hold:
            first, rest = text.split("|", 1)
            stream(mid, first, spread)
            for _ in range(600):
                if os.path.exists(hold): break
                time.sleep(0.1)
            stream(mid, rest, spread)
        else:
            stream(mid, text, spread)
    emit({"type": "assistant", "message": {"id": mid, "role": "assistant", "content": [{"type": "text", "text": text.replace("|", "")}]}})
    if partial:
        emit({"type": "stream_event", "event": {"type": "content_block_stop", "index": 0}, "session_id": sid, "parent_tool_use_id": None, "api_message_id": mid})
        emit({"type": "stream_event", "event": {"type": "message_stop"}, "session_id": sid, "parent_tool_use_id": None, "api_message_id": mid})

if "--output-format" in args and args[args.index("--output-format") + 1] in ("text", "json"):
    question = sys.stdin.read()  # a Haiku question (model pick, chat title)
    log("ask", args=args, text=question, cwd=os.getcwd())
    answer = "Standard | ordinary work"
    picking = "Pick its profile" in question or "Pick the profile" in question
    pick_hold = os.environ.get("FAKE_PICK_HOLD")
    if picking and pick_hold:
        until = time.time() + 300
        while os.path.exists(pick_hold) and time.time() < until:
            time.sleep(0.05)
        log("answer", text=answer)
    elif picking and float(os.environ.get("FAKE_PICK_SECONDS") or 0) > 0:
        time.sleep(float(os.environ["FAKE_PICK_SECONDS"]))
        log("answer", text=answer)
    if args[args.index("--output-format") + 1] == "json":  # as claude -p prints it: the result object on one line
        print(json.dumps({"type": "result", "subtype": "success", "is_error": False, "result": answer, "duration_ms": 10}))
    else:
        print(answer)
    sys.exit(0)

# FAKE_DIE_ON_START (WOR-0416): die before running, as Windows' 0xC0000142 does, once per file
_die = os.environ.get("FAKE_DIE_ON_START")
if _die and os.path.exists(_die):
    try:
        os.remove(_die)
    except OSError:
        pass
    log("died", args=args)
    os._exit(0xC0000142 - (1 << 32))  # -1073741502: os._exit takes a C int

# --resume <id> carries on that session, as the real CLI does (WOR-0209)
sid = args[args.index("--resume") + 1] if "--resume" in args else "fake-%d" % os.getpid()

def claude_key(folder):
    """the folder Claude keeps a working folder's sessions under: its real path, every character not an ASCII letter or
    digit as '-'; over 200 characters, the first 200, '-' and the base-36 Java string hash of the path"""
    path = os.path.realpath(folder)
    key = "".join(c if c.isascii() and c.isalnum() else "-" for c in path)
    if len(key) <= 200:
        return key
    h = 0
    for c in path:
        h = (h * 31 + ord(c)) & 0xFFFFFFFF
    h = abs(h - (1 << 32) if h >= 1 << 31 else h)
    digits, out = "0123456789abcdefghijklmnopqrstuvwxyz", ""
    while h:
        out, h = digits[h % 36] + out, h // 36
    return key[:200] + "-" + (out or "0")

config = os.environ.get("CLAUDE_CONFIG_DIR")
conversation = os.path.join(config, "projects", claude_key(os.getcwd()), sid + ".jsonl") if config else None

def remember(kind, text):
    """a line of the conversation file, as the real CLI appends one per message"""
    if not conversation:
        return
    try:
        os.makedirs(os.path.dirname(conversation), exist_ok=True)
        with lock, open(conversation, "a", encoding="utf-8") as f:
            f.write(json.dumps({"type": kind, "sessionId": sid, "cwd": os.getcwd(), "message": {"content": text}}) + "\n")
    except OSError:
        pass

# a resumed conversation's totals carry on from its last clean exit's cost-state line (WOR-0249)
if "--resume" in args and conversation and os.path.exists(conversation):
    try:
        with open(conversation, encoding="utf-8") as f:
            for l in f:
                kept = json.loads(l)
                if kept.get("type") == "cost-state":
                    totals = {m: dict(u) for m, u in kept.get("modelUsage", {}).items()}
    except (OSError, ValueError):
        pass

if float(os.environ.get("FAKE_START_SECONDS") or 0) > 0:
    time.sleep(float(os.environ["FAKE_START_SECONDS"]))
log("start", args=args, cwd=os.getcwd(), darg_api=os.environ.get("DARG_API"),
    powershell_tool=os.environ.get("CLAUDE_CODE_USE_POWERSHELL_TOOL"),  # WOR-0313
    conversation=os.path.getsize(conversation) if conversation and os.path.exists(conversation) else None)

# FAKE_NO_SESSION (AGE-0002): refuse a --resume as the real CLI does when it has no such conversation. "1" or "result" plays
# what Claude Code 2.1.326 did on 2026-11-29 for a made-up session id: the reason on stderr, then a result line with
# subtype error_during_execution, num_turns 0, no result text and the reason in errors, and exit code 1, all at once,
# before any message is read. "exit" prints the reason on stderr and exits 1 with no result line. "turn" starts the
# session (init) and ends its first turn in an error about the conversation, staying up as a live session does.
refuse = os.environ.get("FAKE_NO_SESSION")
if refuse == "missing":  # AGE-0009: only what the real CLI refuses, a conversation not under this folder's key
    refuse = "result" if not (conversation and os.path.exists(conversation)) else None
if refuse and "--resume" in args and refuse != "turn":
    gone = args[args.index("--resume") + 1]
    reason = "No conversation found with session ID: %s" % gone
    log("refused", session=gone, mode=refuse)
    sys.stderr.write(reason + "\n")
    sys.stderr.flush()
    if refuse != "exit":
        emit({"type": "result", "subtype": "error_during_execution", "duration_ms": 0, "duration_api_ms": 0, "is_error": True,
              "num_turns": 0, "stop_reason": None, "session_id": gone, "total_cost_usd": 0, "permission_denials": [],
              "errors": [reason], "result_index": 0})
    sys.exit(1)

# FAKE_RESUME_NOTICE (WOR-0259): the stopped background task's account, which ends no turn, ahead of the message
if os.environ.get("FAKE_RESUME_NOTICE") == "1" and "--resume" in args:
    time.sleep(0.3)  # the host has sent its message by now, as Darg had on 2026-12-01
    emit({"type": "system", "subtype": "init", "session_id": sid, "model": "fake", "cwd": os.getcwd(),
          "apiKeySource": "none", "permissionMode": "auto", "mcp_servers": []})
    emit({"type": "result", "subtype": "success", "is_error": False, "duration_ms": 150, "duration_api_ms": 0, "num_turns": 0,
          "result": "", "stop_reason": None, "session_id": sid, "total_cost_usd": 0, "origin": {"kind": "task-notification"}})
    log("resume-notice", session=sid)

rate = float(os.environ.get("FAKE_RATE", "5"))
seconds = float(os.environ.get("FAKE_SECONDS", "60"))
size = int(os.environ.get("FAKE_RESULT", "4000"))
touch = os.environ.get("FAKE_TOUCH") == "1"
touch_every = float(os.environ.get("FAKE_TOUCH_EVERY", "10"))
waiting = {}  # request id -> [event, response]: questions asked of the host, until it answers

def ask(n, image=None):
    rid = "ask-%d-%d" % (os.getpid(), n)
    slot = [threading.Event(), None]
    waiting[rid] = slot
    emit({"type": "control_request", "request_id": rid, "request": {"subtype": "can_use_tool", "tool_name": "AskUserQuestion",
          "input": {"questions": [{"question": "Which board?" + (" Look at " + image if image else ""), "header": "Board", "multiSelect": False,
                                   "options": [{"label": "Main", "description": "the inbox"}, {"label": "Elsewhere", "description": "another board"}]}]},
          "tool_use_id": "tq%d" % n, "requires_user_interaction": True}})
    slot[0].wait()
    answer = slot[1] or {}
    log("answered", response=answer)
    return answer

def permit(n):
    rid = "perm-%d-%d" % (os.getpid(), n)
    slot = [threading.Event(), None]
    waiting[rid] = slot
    emit({"type": "control_request", "request_id": rid, "request": {"subtype": "can_use_tool", "tool_name": "Bash",
          "input": {"command": "echo fake", "description": "Say fake"}, "tool_use_id": "tp%d" % n}})
    slot[0].wait()
    answer = slot[1] or {}
    log("permitted", response=answer)
    return answer

def new_card(project, title):
    import urllib.request
    # as Fettle is told to write one (WOR-0254): new-card refuses a description under amber
    description = ("**What is wanted:** %s, as asked in the chat, written out by the fake Fettle with enough words to say it.\n"
                   "**Where:** the project's board.\n**Done when:** the card is on the board." % title)
    body = json.dumps({"project": project, "title": title, "description": description}).encode("utf-8")
    req = urllib.request.Request(os.environ["DARG_API"] + "/new-card", data=body, method="POST")
    with urllib.request.urlopen(req, timeout=30) as r:
        return json.loads(r.read().decode("utf-8"))

asks = 0

PLAN = """---
kind: feature
status: draft
---
# Fake plan

What the fake planner drafted.

## Goals
- FAKE_OLD goal.

## Not doing
- Nothing much.

## Questions

### Which way?
- **This way** (recommended): the quick one.
- **That way**: the slow one.

## Design
FAKE_OLD design.

## Cards

### First card
A card the fake planner proposes, with enough words in it to say what is wanted and why it matters to the plan here.
**Where:** `src/First.cs`
**Done when:** the first thing works.
**Blocked by:** none
"""

def background(path):
    """A background task that runs while path exists (FAKE_BACKGROUND, WOR-0255), reported as the real CLI reports one."""
    task = {"task_id": "bg1", "run_id": "run1", "task_type": "local_bash", "description": "Watch the job"}
    emit({"type": "system", "subtype": "background_tasks_changed", "tasks": [task]})
    emit({"type": "system", "subtype": "task_started", "task_id": "bg1", "tool_use_id": "bg", "is_backgrounded": True,
          "task_type": "local_bash", "description": "Watch the job"})
    log("background", state="started")
    def wait():
        while os.path.exists(path):
            time.sleep(0.1)
        emit({"type": "system", "subtype": "task_updated", "task_id": "bg1", "patch": {"status": "completed"}})
        emit({"type": "system", "subtype": "task_notification", "task_id": "bg1", "tool_use_id": "bg", "status": "completed",
              "summary": "Background command completed (exit code 0)"})
        emit({"type": "system", "subtype": "background_tasks_changed", "tasks": []})
        log("background", state="ended")
        work("Background task finished")  # the CLI wakes the session by itself
    threading.Thread(target=wait, daemon=True).start()

verdict = None  # FAKE_VERDICT: kept for the process's later turns (a send-back or recheck doesn't carry the task)

def move_card(path, status):
    # MER-0009: a card moved the way an agent is told to, by its Status line alone: its Status set and its Rank line
    # taken out, nothing else in the file or on the board touched
    with open(path, encoding="utf-8", newline="") as f:
        raw = f.read()
    crlf = "\r\n" in raw
    text = raw.replace("\r\n", "\n")
    text = re.sub(r"^- \*\*Status:\*\*.*$", lambda m: "- **Status:** " + status, text, count=1, flags=re.M)
    text = re.sub(r"^- \*\*Rank:\*\*.*\n", "", text, flags=re.M)
    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(text.replace("\n", "\r\n") if crlf else text)

def work(text):
    global asks, verdict
    said_verdict = re.search(r"FAKE_VERDICT (PASS|FAIL)", text)
    if said_verdict:
        verdict = said_verdict.group(1)
    card = re.search(r"Card file: (.+)", text)
    card = card.group(1).strip() if card else None
    started = time.time()
    # as the real CLI starts a turn: its SessionStart hook, then init with its MCP servers (one down, as tabby is here)
    emit({"type": "system", "subtype": "hook_started", "hook_name": "SessionStart:startup", "hook_event": "SessionStart"})
    emit({"type": "system", "subtype": "hook_response", "hook_name": "SessionStart:startup", "hook_event": "SessionStart", "outcome": "success"})
    emit({"type": "system", "subtype": "init", "session_id": sid, "model": "fake", "cwd": os.getcwd(),
          "apiKeySource": "none", "permissionMode": "auto",
          "mcp_servers": [{"name": "fake-mcp", "status": "connected"}, {"name": "down-mcp", "status": "failed"}]})
    if refuse == "turn" and "--resume" in args:
        log("refused", session=sid, mode=refuse)
        emit({"type": "result", "subtype": "error_during_execution", "is_error": True, "num_turns": 0, "total_cost_usd": 0.0,
              "errors": ["Couldn't read the conversation for session %s" % sid], "duration_ms": 0, "duration_api_ms": 0})
        return
    limited = re.search(r"FAKE_LIMIT (-?\d+)", text)
    if limited:
        resets = int(time.time()) + int(limited.group(1))
        log("limit", resets=resets)
        emit({"type": "rate_limit_event", "rate_limit_info": {"status": "rejected", "resetsAt": resets, "rateLimitType": "five_hour"}})
        emit({"type": "result", "subtype": "success", "is_error": True, "num_turns": 1, "total_cost_usd": 0.0,
              "result": "You've hit your 5-hour limit - resets " + time.strftime("%I:%M%p", time.localtime(resets)).lstrip("0").lower(),
              "duration_ms": 10, "duration_api_ms": 0})
        return
    if "FAKE_TURN_ERROR" in text:  # a turn that fails (WOR-0469)
        emit({"type": "result", "subtype": "success", "is_error": True, "num_turns": 1, "total_cost_usd": 0.0,
              "result": "The turn failed on purpose.", "duration_ms": 10, "duration_api_ms": 0})
        return
    held = re.search(r"FAKE_STREAM (\S+)", text)
    if held:
        say("Streaming reply, part one.| Part two.", hold=held.group(1))
    if "FAKE_ASK" in text:
        asks += 1
        img = re.search(r"FAKE_ASK_IMAGE (\S+)", text)
        answer = ask(asks, img.group(1) if img else None)
        picked = next(iter(((answer.get("updatedInput") or {}).get("answers") or {}).values()), "nothing")
        emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "Picked: " + picked}]}})
    if "FAKE_PERMIT" in text:
        asks += 1
        answer = permit(asks)
        emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "Bash: " + str(answer.get("behavior"))}]}})
    moved = re.search(r"^FAKE_MOVE_TO (.+)$", text, flags=re.M)  # a line of the card's description: the card goes to that Status
    if moved and card:
        move_card(card, moved.group(1).strip())
        emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "Moved it to " + moved.group(1).strip() + "."}]}})
    made = re.search(r"FAKE_CARD (\S+): (.+)", text)
    if made:
        try:
            got = new_card(made.group(1), made.group(2).strip())
            emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "Made " + got["link"] + "."}]}})
        except Exception as e:
            emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "new-card failed: %s" % e}]}})
    plan = re.search(r"Plan file: (.+)", text)
    if plan and "FAKE_PLAN" in text:
        parent = re.search(r"^\s*parent: (\S+)\s*$", text, re.M)
        with open(plan.group(1).strip(), "w", encoding="utf-8") as f:
            f.write(PLAN.replace("status: draft\n", "status: draft\nparent: %s\n" % parent.group(1), 1) if parent else PLAN)
        emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "Drafted the plan."}]}})
    if plan and "FAKE_REWRITE" in text:
        path = plan.group(1).strip()
        with open(path, encoding="utf-8") as f: body = f.read()
        with open(path, "w", encoding="utf-8") as f: f.write(body.replace("FAKE_OLD", "FAKE_NEW"))
        emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "Changed the plan."}]}})
    if plan and "FAKE_REWORD" in text:
        path = plan.group(1).strip()
        with open(path, encoding="utf-8") as f: body = f.read()
        with open(path, "w", encoding="utf-8") as f: f.write(body.replace("the slow one.", "the slow one, reworded."))
        emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "Reworded a question."}]}})
    if plan and "FAKE_ADDQ" in text:
        path = plan.group(1).strip()
        with open(path, encoding="utf-8") as f: body = f.read()
        added = "the slow one.\n\n### Added by the planner?\n- **Yes** (recommended): y.\n- **No**: n.\n"
        with open(path, "w", encoding="utf-8") as f: f.write(body.replace("the slow one.\n", added, 1))
        emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "Added a question."}]}})
    shot = re.search(r"FAKE_IMAGE (\S+)", text)
    if shot:
        import base64
        with open(shot.group(1), "rb") as f: data = base64.b64encode(f.read()).decode("ascii")
        emit({"type": "assistant", "message": {"content": [{"type": "tool_use", "id": "shot", "name": "mcp__fake__screenshot", "input": {}}]}})
        emit({"type": "user", "message": {"content": [{"type": "tool_result", "tool_use_id": "shot", "content": [
            {"type": "text", "text": "Took a screenshot."}, {"type": "image", "source": {"type": "base64", "media_type": "image/png", "data": data}}]}]}})
    shown = re.search(r"FAKE_SHOW (\S+)", text)
    if shown:
        emit({"type": "assistant", "message": {"content": [{"type": "tool_use", "id": "show", "name": "Bash", "input": {"command": "python make.py"}}]}})
        emit({"type": "user", "message": {"content": [{"type": "tool_result", "tool_use_id": "show", "content": "Saved " + shown.group(1)}]}})
    for k, looked in enumerate(re.finditer(r"FAKE_READ (\S+)", text)):
        look = "look" if k == 0 else f"look{k + 1}"
        emit({"type": "assistant", "message": {"content": [{"type": "tool_use", "id": look, "name": "Read", "input": {"file_path": looked.group(1)}}]}})
        # as the real CLI's Read of a picture answers (2.1.326): the file's bytes as the result's one image block
        import base64
        with open(looked.group(1), "rb") as f: data = base64.b64encode(f.read()).decode("ascii")
        kind = "image/jpeg" if looked.group(1).lower().endswith((".jpg", ".jpeg")) else "image/png"
        emit({"type": "user", "message": {"content": [{"type": "tool_result", "tool_use_id": look, "content": [
            {"type": "image", "source": {"type": "base64", "media_type": kind, "data": data}}]}]}})
    spawn = re.search(r"FAKE_SPAWN (\S+)", text)
    if spawn:
        command = ("(Start-Process -FilePath powershell -ArgumentList '-NoProfile','-Command','Start-Sleep 600' -WindowStyle Hidden -PassThru).Id"
                   " | Set-Content -LiteralPath '%s'" % spawn.group(1))
        subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-Command", command], stdin=subprocess.DEVNULL,
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "Left a process running."}]}})
    bg = re.search(r"FAKE_BACKGROUND (\S+)", text)
    if bg:
        background(bg.group(1))
    quiet = re.search(r"FAKE_QUIET (\S+)", text)
    if quiet:  # says nothing while the file exists (up to 2 minutes), as Claude does when it has gone quiet (WOR-0466)
        began = time.time()
        while os.path.exists(quiet.group(1)) and time.time() - began < 120:
            time.sleep(0.05)
    end = time.time() + seconds
    last_touch = time.time()
    n = 0
    hold = os.environ.get("FAKE_HOLD")
    while time.time() < end:
        if hold and n > 0 and not os.path.exists(hold):
            break
        n += 1
        say(f"Step {n}: " + "looking at the code " * reply, spread=0.5 / rate)
        emit({"type": "assistant", "message": {"content": [{"type": "tool_use", "id": f"t{n}", "name": "Read",
                                                             "input": {"file_path": f"src/File{n}.cs"}}]}})
        emit({"type": "user", "message": {"content": [{"type": "tool_result", "tool_use_id": f"t{n}", "content": "x" * size}]}})
        if touch and card and time.time() - last_touch > touch_every:
            last_touch = time.time()
            try:
                with open(card, encoding="utf-8") as f: body = f.read()
                with open(card, "w", encoding="utf-8") as f: f.write(body)
            except OSError:
                pass
        time.sleep((0.5 if partial else 1) / rate)  # streamed, half the step went on writing its text
    if bg:  # a turn that sets a task going ends waiting on it, as a real one does: the verdict comes on the turn its end starts
        emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "The suite is running in the background; I'll check its result when it ends."}]}})
    elif verdict:
        emit({"type": "assistant", "message": {"content": [{"type": "text", "text": "Checked the work.\n\n## Evidence\n### Checked\n- [ran] the fake suite printed Passed; the task required it to pass\n### Not checked\n- None\n\nVERDICT: " + verdict}]}})
    remember("assistant", "done after %d steps" % n)  # written before the result, as the real CLI's transcript is
    usage = totals.setdefault(usage_model, {"inputTokens": 0, "outputTokens": 0, "cacheReadInputTokens": 0, "cacheCreationInputTokens": 0, "costUSD": 0.0})
    for k, by in (("inputTokens", 1000), ("outputTokens", 200), ("cacheReadInputTokens", 5000), ("cacheCreationInputTokens", 800), ("costUSD", 0.01)):
        usage[k] = round(usage[k] + by, 4)
    emit({"type": "result", "is_error": False, "result": "done", "total_cost_usd": 0.0,
          "duration_ms": int((time.time() - started) * 1000), "duration_api_ms": 0, "modelUsage": {m: dict(u) for m, u in totals.items()}})

for line in sys.stdin:
    try:
        m = json.loads(line)
    except ValueError:
        continue
    if m.get("type") == "control_request":
        request = m.get("request") or {}
        if request.get("subtype") != "initialize":
            log("control", subtype=request.get("subtype"), request=request)
        emit({"type": "control_response", "response": {"subtype": "success", "request_id": m.get("request_id"), "response": {}}})
    elif m.get("type") == "control_response":  # the host answering a question (FAKE_ASK)
        r = m.get("response") or {}
        slot = waiting.pop(r.get("request_id"), None)
        if slot:
            slot[1] = r.get("response")
            slot[0].set()
    elif m.get("type") == "user":
        content = m["message"]["content"]
        text = content if isinstance(content, str) else "".join(c.get("text", "") for c in content if isinstance(c, dict))
        # the pictures sent with it (WOR-0400), as the media type and size of each image block
        images = [] if isinstance(content, str) else [
            {"media_type": (c.get("source") or {}).get("media_type"), "bytes": len(base64.b64decode((c.get("source") or {}).get("data") or ""))}
            for c in content if isinstance(c, dict) and c.get("type") == "image"]
        log("message", text=text, images=images)
        remember("user", text)
        threading.Thread(target=work, args=(text,), daemon=True).start()

# stdin closed: a clean exit writes the totals a resume carries on from, as the real CLI's does (WOR-0249)
if conversation and totals:
    try:
        with lock, open(conversation, "a", encoding="utf-8") as f:
            f.write(json.dumps({"type": "cost-state", "sessionId": sid, "modelUsage": {m: dict(u) for m, u in totals.items()}}))
            f.write(chr(10))
    except OSError:
        pass
