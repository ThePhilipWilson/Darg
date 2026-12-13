using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Agents;

/// <summary>What an agent's session says, parsed from Claude Code's stream-json output.</summary>
public abstract record AgentEvent;
/// <param name="ApiKeySource">Where Claude Code's login comes from: "none" means no API key, so the
/// person's Claude subscription; anything else names the API key's source (and real per-token cost).</param>
public sealed record SessionStarted(string SessionId, string Model, string Cwd, string ApiKeySource = "none", string PermissionMode = "") : AgentEvent
{
    public bool OnSubscription => ApiKeySource is "" or "none";
}
/// <summary>The session's permission mode changed (asked for by the host, or by the agent itself, as when it leaves plan mode).</summary>
public sealed record ModeChanged(string Mode) : AgentEvent;
/// <summary>The session now runs on this model (its full name), after the host asked for a change.</summary>
public sealed record ModelChanged(string Model) : AgentEvent;
/// <summary>The session refused something the host asked of it (a model, mode or effort it won't take).</summary>
public sealed record ControlFailed(string RequestId, string Error) : AgentEvent;

/// <summary>One of the choices for a session setting: what Claude Code takes, and what the person reads.</summary>
public sealed record AgentChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>What can be changed in a running session (and given at the start of one): model, effort and
/// permission mode. "default" leaves it to the person's own Claude settings. Bypass permissions is left out:
/// a session refuses it unless it was launched with --dangerously-skip-permissions.</summary>
public static class AgentChoices
{
    public const string Default = "default";
    /// <summary>The mode a new agent starts in, whatever the person's settings say: Auto, so it gets on with the
    /// work and only asks about what Claude Code's classifier holds back. Picking another mode overrides it.</summary>
    public const string NewAgentMode = "auto";

    public static readonly IReadOnlyList<AgentChoice> Models =
    [
        new(Default, "Model: default"), new("opus", "Opus"), new("fable", "Fable"), new("sonnet", "Sonnet"), new("haiku", "Haiku"),
    ];
    public static readonly IReadOnlyList<AgentChoice> Efforts =
    [
        new(Default, "Effort: default"), new("low", "Effort: low"), new("medium", "Effort: medium"), new("high", "Effort: high"),
        new("xhigh", "Effort: xhigh"), new("max", "Effort: max"),
    ];
    public static readonly IReadOnlyList<AgentChoice> Modes =
    [
        new(Default, "Ask before acting"), new("acceptEdits", "Accept edits"), new("auto", "Auto"), new("plan", "Plan"),
        new("dontAsk", "Don't ask (deny unallowed)"),
    ];

    /// <summary>The model list with the default named, e.g. "Model: default (Opus 5.5)"; just "Model: default"
    /// when it isn't known.</summary>
    public static IReadOnlyList<AgentChoice> ModelsWithDefault(string? defaultModel) =>
        string.IsNullOrWhiteSpace(defaultModel) ? Models
            : [new(Default, $"Model: default ({ModelName(defaultModel)})"), .. Models.Skip(1)];

    /// <summary><see cref="DefaultModelKept"/> without ever reading the disk here (WOR-0342: a folder's first ask, on the UI
    /// thread, held it 20 s with the drive saturated): false when the folder has no kept answer yet, so the caller reads it
    /// on the pool. A kept answer is read again on the pool, as DefaultModelKept does.</summary>
    public static bool TryDefaultModelKept(string? cwd, out string? model)
    {
        var env = Environment.GetEnvironmentVariable("ANTHROPIC_MODEL") + "|" + Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (Kept.TryGetValue(cwd ?? "", out var kept) && kept.Env == env) { model = DefaultModelKept(cwd); return true; }
        model = null;
        return false;
    }

    /// <summary><see cref="DefaultModel"/> as last read for the folder, read again on the pool each time it's asked (WOR-0318:
    /// a new agent's constructor read up to three settings files on the UI thread, 100 ms each on a busy drive, ten at once
    /// when a flow's stages started together). Only a folder's first ask reads there and then. For a label: a change to the
    /// settings shows from the next agent on.</summary>
    public static string? DefaultModelKept(string? cwd)
    {
        var key = cwd ?? "";
        var env = Environment.GetEnvironmentVariable("ANTHROPIC_MODEL") + "|" + Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (!Kept.TryGetValue(key, out var kept) || kept.Env != env)
        {
            var read = DefaultModel(cwd);
            Kept[key] = (env, read);
            return read;
        }
        if (Rereading.TryAdd(key, 0))
            _ = Task.Run(() =>
            {
                try { Kept[key] = (env, DefaultModel(cwd)); }
                finally { Rereading.TryRemove(key, out _); }
            });
        return kept.Model;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Env, string? Model)> Kept = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Rereading = new();

    /// <summary>The model a session started in <paramref name="cwd"/> with no --model gets, as Claude Code
    /// picks it: ANTHROPIC_MODEL, else "model" in the project's .claude/settings.local.json, its
    /// .claude/settings.json, then the person's own settings.json. Null when none says (the account's default,
    /// which only a running session reports).</summary>
    public static string? DefaultModel(string? cwd, string? home = null)
    {
        if (Environment.GetEnvironmentVariable("ANTHROPIC_MODEL") is { Length: > 0 } env) return env;
        home ??= Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir
            : UserHome.Claude;
        var files = new List<string>();
        if (!string.IsNullOrEmpty(cwd))
        {
            files.Add(Path.Combine(cwd, ".claude", "settings.local.json"));
            files.Add(Path.Combine(cwd, ".claude", "settings.json"));
        }
        files.Add(Path.Combine(home, "settings.json"));
        foreach (var f in files)
        {
            try
            {
                if (File.Exists(f) && JsonNode.Parse(File.ReadAllText(f)) is JsonObject o
                    && o["model"] is JsonValue v && v.TryGetValue<string>(out var m) && m.Trim().Length > 0) return m.Trim();
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>A model id or alias as a person says it: "claude-opus-5-5" is "Opus 5.5", "opus[1m]" is
    /// "Opus (1M)", "claude-haiku-4-5-20251001" is "Haiku 4.5". Anything else is shown as given.</summary>
    public static string ModelName(string model)
    {
        var s = model.Trim();
        var suffix = "";
        if (s.EndsWith(']') && s.LastIndexOf('[') is var b and > 0)
        {
            suffix = $" ({s[(b + 1)..^1].ToUpperInvariant()})";
            s = s[..b];
        }
        if (s.StartsWith("claude-", StringComparison.OrdinalIgnoreCase)) s = s["claude-".Length..];
        var parts = s.Split('-', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count == 0) return model;
        if (parts.Count > 1 && parts[^1].Length == 8 && parts[^1].All(char.IsDigit)) parts.RemoveAt(parts.Count - 1); // a date stamp
        if (!parts[0].All(char.IsLetter)) return model;
        var name = char.ToUpperInvariant(parts[0][0]) + parts[0][1..].ToLowerInvariant();
        var version = parts.Skip(1).ToList();
        if (version.Count > 0 && !version.All(p => p.All(char.IsDigit))) return model;
        return name + (version.Count > 0 ? " " + string.Join('.', version) : "") + suffix;
    }

    /// <summary>The flags that start (or resume) a session with these choices; a default adds nothing.</summary>
    public static IEnumerable<string> LaunchArgs(string? model, string? effort, string? mode)
    {
        if (model is { Length: > 0 } and not Default) { yield return "--model"; yield return model; }
        if (effort is { Length: > 0 } and not Default) { yield return "--effort"; yield return effort; }
        if (mode is { Length: > 0 } and not Default) { yield return "--permission-mode"; yield return mode; }
    }

    /// <summary>The choice for a value: a known one, else a made-up entry so a value set elsewhere still shows.</summary>
    public static AgentChoice Find(IReadOnlyList<AgentChoice> list, string? value) =>
        list.FirstOrDefault(c => string.Equals(c.Value, value, StringComparison.OrdinalIgnoreCase))
        ?? (string.IsNullOrEmpty(value) || value == "manual" ? list[0] : new AgentChoice(value, value));
}
/// <param name="MessageId">The API message it belongs to (the stream's message id), so the text streamed for it is replaced
/// by this, the whole of it; null when the line didn't say.</param>
public sealed record AssistantText(string Text, string? MessageId = null) : AgentEvent;
/// <summary>Text the agent is writing, as Claude Code streams it with --include-partial-messages (WOR-0234): the next
/// piece of content block <paramref name="Index"/> of message <paramref name="MessageId"/>. The whole message follows as an
/// <see cref="AssistantText"/>, which replaces what was streamed. Only the session's own replies: a subagent's are left out.</summary>
public sealed record AssistantDelta(string MessageId, int Index, string Text) : AgentEvent;
public sealed record ToolCall(string Id, string Name, JsonObject Input) : AgentEvent;
/// <param name="Images">Images the tool returned in its result (an MCP tool's image content), as file bytes.</param>
public sealed record ToolResult(string ToolUseId, string Text, bool IsError, IReadOnlyList<byte[]>? Images = null) : AgentEvent;
/// <summary>The session needs the host's say before a tool runs. AskUserQuestion arrives this way too
/// (RequiresUser is true): it is answered by allowing it with the answers added to its input.</summary>
public sealed record PermissionAsked(string RequestId, string ToolName, JsonObject Input, bool RequiresUser) : AgentEvent;
public sealed record TurnFinished(bool IsError, string Text, double? CostUsd) : AgentEvent
{
    /// <summary>The process's token totals per model as the turn ended (its result line's modelUsage, counted from the
    /// process's start, WOR-0249).</summary>
    public IReadOnlyList<ModelTokens> Totals { get; init; } = [];
    /// <summary>What this turn alone used, per model: set by <see cref="AgentSession"/> from <see cref="Totals"/>.</summary>
    public IReadOnlyList<ModelTokens> Used { get; init; } = [];
    /// <summary>Not the end of a turn (WOR-0259): Claude Code's account of a task notification it took without calling the
    /// model (<c>num_turns</c> 0, <c>origin.kind</c> task-notification). A session resumed with a background task left over
    /// from the process before reports that task stopped this way, before it reads the message it was resumed with
    /// (measured on 2.1.326, 2026-12-01), so taken as the turn's end it ended a carried-on card agent's turn as it began.</summary>
    public bool NoTurn { get; init; }
}
public sealed record SessionExited(int ExitCode, string Stderr) : AgentEvent;
/// <summary>The session's background tasks still running (WOR-0255): a Bash run in the background, a Monitor, a
/// background agent. Claude Code sends the whole list (a <c>background_tasks_changed</c> line) whenever one starts or ends,
/// empty once the last has ended, and when one ends in an idle session it starts a turn by itself to take its result, so
/// the session is waiting on them, not finished (measured on 2.1.326, 2026-11-30).</summary>
public sealed record BackgroundTasks(IReadOnlyList<string> Running) : AgentEvent;
/// <summary>Claude Code's word on the usage limit (a rate_limit_event). Rejected: out of usage until ResetsAt
/// (the turn then fails); otherwise allowed, perhaps with a warning that it's close. Windows: how much of
/// each window (five_hour, seven_day) is used, when the CLI says (its unifiedWindows); empty when it doesn't.</summary>
public sealed record UsageLimited(string Status, DateTimeOffset? ResetsAt, string? Kind) : AgentEvent
{
    public bool Rejected => Status == "rejected";
    public IReadOnlyList<UsageWindow> Windows { get; init; } = [];
}

/// <summary>Turns one line of stream-json into events (none for lines the host doesn't show).</summary>
public static class StreamParser
{
    public static IEnumerable<AgentEvent> Parse(string line) => Read(line) is { } m ? Parse(m) : [];

    /// <summary>One line of stream-json as an object; null for anything else.</summary>
    public static JsonObject? Read(string line)
    {
        try { return JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { return null; }
    }

    public static IEnumerable<AgentEvent> Parse(JsonObject m)
    {
        switch ((string?)m["type"])
        {
            case "system" when (string?)m["subtype"] == "init":
                yield return new SessionStarted((string?)m["session_id"] ?? "", (string?)m["model"] ?? "", (string?)m["cwd"] ?? "",
                    (string?)m["apiKeySource"] ?? "none", (string?)m["permissionMode"] ?? "");
                break;
            case "system" when Str(m["subtype"]) == "background_tasks_changed":
                // each task's description, else its id: what it waits on, in words
                yield return new BackgroundTasks((m["tasks"] as JsonArray ?? []).OfType<JsonObject>()
                    .Select(t => Str(t["description"]) is { Length: > 0 } said ? said : Str(t["task_id"]) ?? "a task").ToList());
                break;
            case "system" when (string?)m["subtype"] == "status" && (string?)m["permissionMode"] is { Length: > 0 } mode:
                yield return new ModeChanged(mode);
                break;
            case "control_response":
                var resp = m["response"];
                if ((string?)resp?["subtype"] == "error")
                    yield return new ControlFailed((string?)resp["request_id"] ?? "", (string?)resp["error"] ?? "refused");
                else if ((string?)resp?["response"]?["model"] is { Length: > 0 } model)
                    yield return new ModelChanged(model);
                break;
            case "assistant":
                foreach (var c in m["message"]?["content"] as JsonArray ?? [])
                {
                    switch ((string?)c?["type"])
                    {
                        case "text" when !string.IsNullOrWhiteSpace((string?)c["text"]):
                            yield return new AssistantText(((string?)c["text"])!.Trim(), Str(m["message"]?["id"]));
                            break;
                        case "tool_use":
                            yield return new ToolCall((string?)c["id"] ?? "", (string?)c["name"] ?? "",
                                c["input"] as JsonObject ?? new JsonObject());
                            break;
                    }
                }
                break;
            case "user":
                foreach (var c in m["message"]?["content"] as JsonArray ?? [])
                    if ((string?)c?["type"] == "tool_result")
                        yield return new ToolResult((string?)c["tool_use_id"] ?? "", ResultText(c["content"]), (bool?)c["is_error"] ?? false,
                            ResultImages(c["content"]));
                break;
            case "control_request" when ((string?)(m["request"]?["subtype"])) == "can_use_tool":
                var r = m["request"]!;
                yield return new PermissionAsked((string?)m["request_id"] ?? "", (string?)r["tool_name"] ?? "",
                    r["input"] as JsonObject ?? new JsonObject(), (bool?)r["requires_user_interaction"] ?? false);
                break;
            case "rate_limit_event" when m["rate_limit_info"] is JsonObject info:
                var windows = new List<UsageWindow>();
                foreach (var (kind, w) in info["unifiedWindows"] as JsonObject ?? [])
                    if (w is JsonObject win && Number(win["utilization"]) is { } used)
                        windows.Add(new UsageWindow(kind, used, Epoch(win["resetsAt"]), Str(win["status"]) ?? ""));
                yield return new UsageLimited(Str(info["status"]) ?? "", Epoch(info["resetsAt"]), Str(info["rateLimitType"])) { Windows = windows };
                break;
            // WOR-0234: a reply as it is written; the whole message comes as an assistant line once it's done
            case "stream_event" when Str(m["parent_tool_use_id"]) is null
                                     && m["event"] is JsonObject ev && Str(ev["type"]) == "content_block_delta"
                                     && ev["delta"] is JsonObject delta && Str(delta["type"]) == "text_delta"
                                     && Str(delta["text"]) is { Length: > 0 } piece:
                yield return new AssistantDelta(Str(m["api_message_id"]) ?? "", Number(ev["index"]) is { } at ? (int)at : 0, piece);
                break;
            case "result":
                // a turn that failed before it began (a resume refused, AGE-0002) has no result text: its reasons are in errors
                var text = Str(m["result"]) is { Length: > 0 } said ? said
                    : string.Join(" ", (m["errors"] as JsonArray ?? []).Select(Str).OfType<string>());
                yield return new TurnFinished((bool?)m["is_error"] ?? false, text, (double?)m["total_cost_usd"])
                {
                    Totals = ModelTokens.FromModelUsage(m["modelUsage"]),
                    // WOR-0259: no model turn, for a task notification (a resumed session's background task reported stopped)
                    NoTurn = IsNoTurn(m),
                };
                break;
        }
    }

    /// <summary>A result line that ends no turn (WOR-0259, <see cref="TurnFinished.NoTurn"/>): a task notification taken
    /// without calling the model.</summary>
    public static bool IsNoTurn(JsonObject m) =>
        !((bool?)m["is_error"] ?? false) && Number(m["num_turns"]) == 0
        && m["origin"] is JsonObject origin && Str(origin["kind"]) == "task-notification";

    // tolerant reads for the rate_limit_event, whose fields have changed shape between CLI versions
    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static double? Number(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;
    static DateTimeOffset? Epoch(JsonNode? n)
    {
        if (Number(n) is not { } secs || secs <= 0 || secs > 253402300799) return null;
        return DateTimeOffset.FromUnixTimeSeconds((long)secs);
    }

    static List<byte[]> ResultImages(JsonNode? content)
    {
        var images = new List<byte[]>();
        foreach (var block in content as JsonArray ?? [])
            if ((string?)block?["type"] == "image" && (string?)block?["source"]?["data"] is { Length: > 0 } b64)
                try { images.Add(Convert.FromBase64String(b64)); } catch (FormatException) { }
        return images;
    }

    static string ResultText(JsonNode? content) => content switch
    {
        JsonValue v => (string?)v ?? "",
        JsonArray a => string.Join("\n", a.Select(x => (string?)x?["type"] == "text" ? (string?)x?["text"] : null).OfType<string>()),
        _ => "",
    };
}

/// <summary>One agent: a real Claude Code session run headless, spoken to over stream-json. The host
/// answers every permission prompt (--permission-prompt-tool stdio), which is also what makes
/// AskUserQuestion available. The person's own hooks, skills, plugins and settings load as usual.</summary>
public sealed class AgentSession : IAsyncDisposable
{
    // its process: replaced only when one dies before it starts (WOR-0416, see Relaunch), under _writeLock
    Process _proc;
    // WOR-0416: every line written while its process has said nothing, so one Windows couldn't start can be started
    // again and sent them all; null once it has written a line (from then a death is the session's, and is said)
    List<string>? _replay = [];
    readonly Lock _replayLock = new();
    // held while a line is written and while a new process replaces a dead one, so the replay goes before what follows
    readonly Lock _writeLock = new();
    // held while a process is started again and while closing is set, so no process is started after DisposeAsync
    readonly Lock _launchLock = new();
    bool _closing;
    int _relaunches;
    volatile bool _relaunching;
    // what the session's process starts, watched so the heavy things it leaves running end with the session (WOR-0170)
    ChildProcesses.ProcessGroup? _group;

    // Git Bash's pipeline programs that LeftBehind names. Declared before it: static fields are set in the order
    // written, and nullable analysis reads the lambda below as touching this field before it is set (CS8602, WOR-0337).
    static readonly HashSet<string> PipelinePrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "tail.exe", "sleep.exe", "cat.exe", "tee.exe", "grep.exe", "head.exe", "sed.exe", "gawk.exe", "awk.exe",
        "sort.exe", "uniq.exe", "wc.exe", "cut.exe", "tr.exe", "less.exe", "yes.exe",
    };
    /// <summary>What an agent may leave running that ends with its session (WOR-0170), by exe name: copies of Darg (and
    /// its test host) and the Android emulator (its qemu, headless or not), with whatever those started. One night agents
    /// left an emulator and debug copies running after they were done; they lived on until Darg closed, and with the
    /// emulator leaking, Windows ran out of memory and the PC bluescreened. Not everything an agent started: a daemon
    /// its tools start for every session to share (claude-draw, Forge) must outlive it. Tests add a name of their own.
    ///
    /// Also the pipeline programs of Git Bash (WOR-0312): a stage of an agent's Bash command has no live parent (see
    /// <see cref="ChildProcesses.Leftovers"/>), so Claude Code ending the command misses it, and one that never ends by
    /// itself lives on: a Monitor's `tail -f log | grep` ran 15 hours after its agent. Still running once the session
    /// has ended, none of these is anyone's daemon. Not bash or sh, which may be what a daemon was started under.</summary>
    public static Func<string, bool> LeftBehind { get; set; } = name =>
        name.Equals("Darg.Desktop.exe", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Darg.Desktop.Tests.exe", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("emulator.exe", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("qemu-system-", StringComparison.OrdinalIgnoreCase) ||
        PipelinePrograms.Contains(name);

    readonly StringBuilder _stderr = new();
    readonly TokenTally _tally = new(); // the process's token totals, so each turn's own use is known (WOR-0249)
    // what's sent goes through a queue written on a thread of its own: a write to stdin blocks until the child reads,
    // and claude reads nothing until it has started up, so a card's prompt (more than the pipe holds) written
    // straight from the UI thread froze the window until then (WOR-0076)
    // (a blocking queue, so the writer thread waits on it alone and never on a pool work item to wake it, WOR-0331)
    readonly System.Collections.Concurrent.BlockingCollection<string> _outbox = new();
    /// <summary>Done once the writer thread has written all it was given (or the child went).</summary>
    readonly TaskCompletionSource _written = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Task _writer => _written.Task;
    int _nextId;

    Action<AgentEvent>? _event;
    SessionExited? _couldntStart;
    readonly Lock _eventLock = new();
    /// <summary>What the session says, on the thread that read it. A handler added after the process failed to start (it is
    /// started off the caller's thread, WOR-0307, so that can come first) is told at once.</summary>
    public event Action<AgentEvent>? Event
    {
        add { SessionExited? failed; lock (_eventLock) { _event += value; failed = _couldntStart; } if (failed is not null) value?.Invoke(failed); }
        remove { lock (_eventLock) _event -= value; }
    }

    void Raise(AgentEvent e) { Action<AgentEvent>? h; lock (_eventLock) h = _event; h?.Invoke(e); }

    void CouldntStart(string why)
    {
        var e = new SessionExited(-1, why);
        Action<AgentEvent>? h;
        lock (_eventLock) { _couldntStart = e; h = _event; }
        h?.Invoke(e);
    }
    public string Cwd { get; }
    public string? SessionId { get; private set; }
    /// <summary>Its process is running, or still being started (WOR-0307); false once it has ended or couldn't start.</summary>
    public bool Running => !_starting.IsCompleted || _starting.Result && (_relaunching || !_proc.HasExited);
    /// <summary>The session's clock (WOR-0206): each step of its start and turns goes to agents.log; null: not timed.</summary>
    public AgentTimings? Timings { get; private set; }
    /// <summary>When its process was started.</summary>
    public DateTime StartedAt { get; private set; } = DateTime.UtcNow;

    AgentSession(Process proc, string cwd) { _proc = proc; Cwd = cwd; }

    /// <summary>The token totals a resumed process carries on from (WOR-0249, <see cref="SessionCarry.CarriedTokens"/>), so
    /// its turns are told from them rather than from nothing. Call before the first message is sent.</summary>
    public void CarryTokens(IEnumerable<ModelTokens> totals) => _tally.CarryOn(totals);

    /// <summary>A spare session taken by an agent (WOR-0235): from here its lines go on the agent's clock, which has its
    /// model pick, so its first turn reads as one with no start-up. The spare's own clock says who took it.</summary>
    public void Retime(AgentTimings timings)
    {
        var was = Timings;
        Timings = timings;
        was?.Note($"spare taken by {timings.AgentId}");
        timings.Note($"took spare session {was?.AgentId ?? "?"} (started {(DateTime.UtcNow - StartedAt).TotalSeconds:0.0} s ago)");
    }

    /// <summary>The claude executable: CLAUDE_PATH, else claude on PATH, else ~/.local/bin/claude.</summary>
    public static string? FindClaude()
    {
        var env = Environment.GetEnvironmentVariable("CLAUDE_PATH");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        var names = OperatingSystem.IsWindows() ? new[] { "claude.exe", "claude.cmd" } : ["claude"];
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            foreach (var n in names)
                if (dir.Length > 0 && File.Exists(Path.Combine(dir, n))) return Path.Combine(dir, n);
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", names[0]);
        return File.Exists(local) ? local : null;
    }

    /// <param name="apiUrl">The Darg API's address with the token (<see cref="ArtifactServer.ApiUrl"/>), set as DARG_API
    /// so an agent calls a command with no token to find (WOR-0138).</param>
    /// <param name="timings">The agent's clock, started when it was made (so its model pick counts); null: not timed.</param>
    public static AgentSession Start(string cwd, string? model = null, IEnumerable<string>? extraArgs = null, string? apiUrl = null, AgentTimings? timings = null)
    {
        var claude = FindClaude() ?? throw new FileNotFoundException("Couldn't find claude. Set CLAUDE_PATH or put it on PATH.");
        var psi = new ProcessStartInfo(claude)
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
                                  "--include-partial-messages", "--permission-prompt-tool", "stdio" })
            psi.ArgumentList.Add(a);
        // WOR-0313: PowerShell in place of Bash on Windows, so no bash, grep, head or tail is started
        foreach (var a in AgentShell.Args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in AgentShell.Env) psi.Environment[k] = v;
        if (model is not null) { psi.ArgumentList.Add("--model"); psi.ArgumentList.Add(model); }
        foreach (var a in extraArgs ?? []) psi.ArgumentList.Add(a);
        if (apiUrl is not null) psi.Environment["DARG_API"] = apiUrl;
        NoBuildNodeReuse(psi);
        SharedConsole.Use(psi); // WOR-0327: on Darg's one hidden console, not a conhost of its own
        return Run(psi, timings);
    }

    /// <summary>WOR-0210: an agent's dotnet builds leave MSBuild worker nodes behind (started with /nodeReuse:true, they
    /// outlive the build and its agent: 4 per build, 60 to 540 MB each). MSBUILDDISABLENODEREUSE=1 makes them exit
    /// with the build; the compiler server is left alone (it idles out itself and speeds every build). Set unless the
    /// person's own environment already says.</summary>
    public static void NoBuildNodeReuse(ProcessStartInfo psi)
    {
        if (psi.Environment.TryGetValue("MSBUILDDISABLENODEREUSE", out var v) && !string.IsNullOrEmpty(v)) return;
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
    }

    /// <summary>Run a session on a process that speaks stream-json (claude, as <see cref="Start(string, string?, IEnumerable{string}?)"/>
    /// sets it up, or a stand-in). Its stdin, stdout and stderr must be redirected.</summary>
    public static AgentSession Run(ProcessStartInfo psi, AgentTimings? timings = null)
    {
        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var s = new AgentSession(proc, psi.WorkingDirectory) { Timings = timings };
        // WOR-0307: the process is started on a pool thread. Process.Start took 40 to 130 ms on the UI thread (more on a busy
        // machine), the largest part of what Work on held the window; what is sent meanwhile waits in the outbox, which the
        // writer only reads once the process is there
        s._starting = Task.Run(() =>
        {
            var spawn = Stopwatch.StartNew();
            s.StartedOnThread = Environment.CurrentManagedThreadId;
            try { proc.Start(); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                // said as an exit, which the agent shows, as Begin showed the exception when this ran on its thread
                s.CouldntStart($"Couldn't start Claude: {e.Message}");
                return false;
            }
            s.StartedAt = DateTime.UtcNow;
            timings?.ProcessStarted(spawn.Elapsed, psi.ArgumentList.Count, psi.ArgumentList.Contains("--resume"));
            s.Attach(proc);
            Pipes.Start("agent in", s.WriteLoop);
            return true;
        });
        s.SendRaw(new JsonObject { ["type"] = "control_request", ["request_id"] = "init", ["request"] = new JsonObject { ["subtype"] = "initialize" } });
        return s;
    }

    /// <summary>Its process being started (WOR-0307): true once it runs, false when it couldn't be started.</summary>
    Task<bool> _starting = Task.FromResult(false);
    /// <summary>For the tests: its start, and the thread that started the process (never the caller's).</summary>
    internal Task<bool> Starting => _starting;
    internal int StartedOnThread { get; private set; }

    /// <summary>A started process's group and stdout and stderr readers.</summary>
    void Attach(Process proc)
    {
        _group = ChildProcesses.Leftovers(proc, LeftBehind);
        proc.StandardInput.AutoFlush = true;
        // WOR-0331: its pipes are read and written on threads of their own, never the pool's (see Pipes)
        Pipes.Start("agent out", () => ReadLoop(proc));
        Pipes.ReadLines(proc.StandardError, l => { lock (_stderr) _stderr.AppendLine(l); }, "agent err");
    }

    /// <summary>Its stdout, line by line, on a thread of its own (WOR-0331).</summary>
    void ReadLoop(Process proc)
    {
        string? line;
        var said = false;
        while ((line = ReadOut(proc)) is not null)
        {
            if (!said) { said = true; lock (_replayLock) _replay = null; }
            try { ReadLine(line); }
            catch (Exception e) { Pipes.Fail("agent out", e); } // a handler's throw: reading goes on, as the pipe must
        }
        proc.WaitForExit();
        string err; lock (_stderr) err = _stderr.ToString();
        // WOR-0416: a claude Windows couldn't start (0xC0000142 short of memory: a code outside 0 to 255, nothing said)
        // never read the conversation, so it isn't a refused resume nor the session's end: start it again
        if (!said && StartFailure.Is(proc.ExitCode, null, err) && Relaunch(proc)) return;
        Timings?.Exited(proc.ExitCode);
        Raise(new SessionExited(proc.ExitCode, err));
    }

    /// <summary>How many times a claude that <see cref="StartFailure"/> says never ran is started again (WOR-0416), each
    /// after the pause <see cref="StartFailure.Pauses"/> gives.</summary>
    static int Relaunches => StartFailure.Pauses.Length;

    /// <summary>WOR-0416: start the same command again, <see cref="StartFailure.Pauses"/> later, in place of a process that
    /// died before it ran, and send it every line the dead one was sent, before anything sent since. False (the death is
    /// said as the session's end) when tries are used up, the session is closing or the start fails.</summary>
    bool Relaunch(Process dead)
    {
        if (_relaunches >= Relaunches) return false;
        _relaunching = true;
        try
        {
            var code = dead.ExitCode;
            Thread.Sleep(StartFailure.Pauses[_relaunches++]);
            Timings?.Note($"claude died before it started ({SyncRound.ExitText(code)}); starting it again");
            var proc = new Process { StartInfo = dead.StartInfo, EnableRaisingEvents = true };
            lock (_writeLock)
            {
                // taken before its reader starts, which forgets the lines once it reads one
                string[] again;
                lock (_replayLock) again = _replay?.ToArray() ?? [];
                lock (_launchLock)
                {
                    if (_closing) return false;
                    try { proc.Start(); }
                    catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }
                    StartedAt = DateTime.UtcNow;
                    var old = _group;
                    lock (_stderr) _stderr.Clear();
                    Attach(proc);
                    old?.Dispose();
                    _proc = proc;
                }
                try { foreach (var l in again) proc.StandardInput.WriteLine(l); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { } // died again: its reader says
            }
            dead.Dispose();
            return true;
        }
        finally { _relaunching = false; }
    }

    void ReadLine(string line)
    {
        if (StreamParser.Read(line) is not { } m) return;
        Timings?.Saw(m); // stamped here, as it's read, not when the UI thread gets to it
        foreach (var parsed in StreamParser.Parse(m))
        {
            var e = parsed is TurnFinished f ? f with { Used = _tally.Turn(f.Totals) } : parsed; // this turn's own tokens (WOR-0249)
            if (e is SessionStarted st) SessionId = st.SessionId;
            if (e is UsageLimited u) UsageMeter.Shared.Report(u);
            Raise(e);
        }
    }

    /// <summary>Queue a line for the session's stdin; it is written in order, off the caller's thread.</summary>
    void SendRaw(JsonObject msg)
    {
        try { _outbox.Add(msg.ToJsonString()); }
        catch (InvalidOperationException) { } // closing: nothing more is sent, as the channel's TryWrite refused it
    }

    static string? ReadOut(Process proc)
    {
        try { return proc.StandardOutput.ReadLine(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { return null; } // it has gone
    }

    /// <summary>Its stdin, written in order on a thread of its own (WOR-0331): a write to a child that isn't reading
    /// blocks, which held a pool thread. Waiting for the next line blocks only this thread.</summary>
    void WriteLoop()
    {
        try
        {
            foreach (var line in _outbox.GetConsumingEnumerable())
                lock (_writeLock)
                {
                    bool kept;
                    lock (_replayLock) { _replay?.Add(line); kept = _replay is not null; }
                    try { _proc.StandardInput.WriteLine(line); }
                    // it has gone. WOR-0416: one that never said a word may be started again and sent this line then
                    catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { if (!kept) break; }
                }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { } // it has gone
        finally { _written.TrySetResult(); }
    }

    /// <summary>A message from the person, as a new turn.</summary>
    public void Send(string text, IEnumerable<string>? imagePaths = null)
    {
        var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } };
        foreach (var p in imagePaths ?? [])
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = MediaType(p), ["data"] = Convert.ToBase64String(File.ReadAllBytes(p)) },
            });
        SendRaw(new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = content } });
        Timings?.Sent();
    }

    public void Allow(string requestId, JsonObject input) => Respond(requestId,
        new JsonObject { ["behavior"] = "allow", ["updatedInput"] = input.DeepClone() });

    public void Deny(string requestId, string message) => Respond(requestId,
        new JsonObject { ["behavior"] = "deny", ["message"] = message });

    /// <summary>Answer an AskUserQuestion: its input with "answers" (question text to chosen label) added.</summary>
    public void Answer(string requestId, JsonObject input, IReadOnlyDictionary<string, string> answers)
    {
        var withAnswers = (JsonObject)input.DeepClone();
        var a = new JsonObject();
        foreach (var (q, v) in answers) a[q] = v;
        withAnswers["answers"] = a;
        Allow(requestId, withAnswers);
    }

    /// <summary>Stop the turn in progress (the session stays open for the next message).</summary>
    public void Interrupt() => SendRaw(new JsonObject
    {
        ["type"] = "control_request", ["request_id"] = $"int-{Interlocked.Increment(ref _nextId)}",
        ["request"] = new JsonObject { ["subtype"] = "interrupt" },
    });

    /// <summary>Switch the session's model ("default" for the person's own). Takes effect from the next turn.</summary>
    public void SetModel(string model) => Control(new JsonObject
    {
        ["subtype"] = "set_model", ["model"] = model == AgentChoices.Default ? null : model,
    });

    /// <summary>Switch the session's effort level ("default" for the person's own).</summary>
    public void SetEffort(string effort) => Control(new JsonObject
    {
        ["subtype"] = "apply_flag_settings",
        ["settings"] = new JsonObject { ["effortLevel"] = effort == AgentChoices.Default ? null : effort },
    });

    /// <summary>Switch the session's permission mode (default, acceptEdits, auto, plan, dontAsk).</summary>
    public void SetPermissionMode(string mode) => Control(new JsonObject { ["subtype"] = "set_permission_mode", ["mode"] = mode });

    void Control(JsonObject request) => SendRaw(new JsonObject
    {
        ["type"] = "control_request", ["request_id"] = $"set-{Interlocked.Increment(ref _nextId)}", ["request"] = request,
    });

    void Respond(string requestId, JsonObject response)
    {
        SendRaw(new JsonObject
        {
            ["type"] = "control_response",
            ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = requestId, ["response"] = response },
        });
        Timings?.Answered(requestId);
    }

    static string MediaType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", _ => "image/png",
    };

    public async ValueTask DisposeAsync()
    {
        // what was sent goes first; a child that still hasn't read it after a while is stuck, and is ended
        _outbox.CompleteAdding();
        lock (_launchLock) _closing = true; // WOR-0416: a process that died before it ran isn't started again now
        if (!await _starting) { _proc.Dispose(); return; } // it never ran (WOR-0307: started off the caller's thread)
        try { await _writer.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException) { try { _proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
        try { _proc.StandardInput.Close(); } catch (Exception e) when (e is InvalidOperationException or IOException) { }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException) { try { _proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
        _group?.Dispose(); // the Darg copies and emulators it left running go with it
        _proc.Dispose();
    }
}
