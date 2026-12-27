using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Darg.Core.Agents.Adapters;

namespace Darg.Core.Agents;

public abstract record AgentEvent;
public sealed record SessionStarted(string SessionId, string Model, string Cwd, string ApiKeySource = "none", string PermissionMode = "") : AgentEvent
{
    public bool OnSubscription => ApiKeySource is "" or "none";
}
public sealed record ModeChanged(string Mode) : AgentEvent;
public sealed record ModelChanged(string Model) : AgentEvent;
public sealed record ControlFailed(string RequestId, string Error) : AgentEvent;

public sealed record AgentChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

public static class AgentChoices
{
    public const string Default = "default";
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

    public static IReadOnlyList<AgentChoice> ModelsWithDefault(string? defaultModel) =>
        string.IsNullOrWhiteSpace(defaultModel) ? Models
            : [new(Default, $"Model: default ({ModelName(defaultModel)})"), .. Models.Skip(1)];

    public static bool TryDefaultModelKept(string? cwd, IEnvironment environment, out string? model)
    {
        var env = environment.Variable("ANTHROPIC_MODEL") + "|" + environment.Variable("CLAUDE_CONFIG_DIR");
        if (Kept.TryGetValue(cwd ?? "", out var kept) && kept.Env == env) { model = DefaultModelKept(cwd, environment); return true; }
        model = null;
        return false;
    }

    public static string? DefaultModelKept(string? cwd, IEnvironment environment)
    {
        var key = cwd ?? "";
        var env = environment.Variable("ANTHROPIC_MODEL") + "|" + environment.Variable("CLAUDE_CONFIG_DIR");
        if (!Kept.TryGetValue(key, out var kept) || kept.Env != env)
        {
            var read = DefaultModel(cwd, environment);
            Kept[key] = (env, read);
            return read;
        }
        if (Rereading.TryAdd(key, 0))
            _ = Task.Run(() =>
            {
                try { Kept[key] = (env, DefaultModel(cwd, environment)); }
                finally { Rereading.TryRemove(key, out _); }
            });
        return kept.Model;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Env, string? Model)> Kept = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Rereading = new();

    public static string? DefaultModel(string? cwd, IEnvironment env, string? home = null, IFileStore? store = null)
    {
        if (env.Variable("ANTHROPIC_MODEL") is { Length: > 0 } model) return model;
        home ??= UserHome.ClaudeConfig(env);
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
                if ((store ?? AgentStoreSeams.Files).Exists(f) && JsonNode.Parse((store ?? AgentStoreSeams.Files).ReadAllText(f)) is JsonObject o
                    && o["model"] is JsonValue v && v.TryGetValue<string>(out var m) && m.Trim().Length > 0) return m.Trim();
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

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
        if (parts.Count > 1 && parts[^1].Length == 8 && parts[^1].All(char.IsDigit)) parts.RemoveAt(parts.Count - 1);
        if (!parts[0].All(char.IsLetter)) return model;
        var name = char.ToUpperInvariant(parts[0][0]) + parts[0][1..].ToLowerInvariant();
        var version = parts.Skip(1).ToList();
        if (version.Count > 0 && !version.All(p => p.All(char.IsDigit))) return model;
        return name + (version.Count > 0 ? " " + string.Join('.', version) : "") + suffix;
    }

    public static IEnumerable<string> LaunchArgs(string? model, string? effort, string? mode)
    {
        if (model is { Length: > 0 } and not Default) { yield return "--model"; yield return model; }
        if (effort is { Length: > 0 } and not Default) { yield return "--effort"; yield return effort; }
        if (mode is { Length: > 0 } and not Default) { yield return "--permission-mode"; yield return mode; }
    }

    public static AgentChoice Find(IReadOnlyList<AgentChoice> list, string? value) =>
        list.FirstOrDefault(c => string.Equals(c.Value, value, StringComparison.OrdinalIgnoreCase))
        ?? (string.IsNullOrEmpty(value) || value == "manual" ? list[0] : new AgentChoice(value, value));
}
public sealed record AssistantText(string Text, string? MessageId = null) : AgentEvent;
public sealed record AssistantDelta(string MessageId, int Index, string Text) : AgentEvent;
public sealed record ToolCall(string Id, string Name, JsonObject Input) : AgentEvent;
public sealed record ToolResult(string ToolUseId, string Text, bool IsError, IReadOnlyList<byte[]>? Images = null) : AgentEvent;
public sealed record PermissionAsked(string RequestId, string ToolName, JsonObject Input, bool RequiresUser) : AgentEvent;
public sealed record TurnFinished(bool IsError, string Text, double? CostUsd) : AgentEvent
{
    public IReadOnlyList<ModelTokens> Totals { get; init; } = [];
    public IReadOnlyList<ModelTokens> Used { get; init; } = [];
    public bool NoTurn { get; init; }
}
public sealed record SessionExited(int ExitCode, string Stderr) : AgentEvent;
public sealed record BackgroundTasks(IReadOnlyList<string> Running) : AgentEvent;
public sealed record UsageLimited(string Status, DateTimeOffset? ResetsAt, string? Kind) : AgentEvent
{
    public bool Rejected => Status == "rejected";
    public IReadOnlyList<UsageWindow> Windows { get; init; } = [];
}

public static class StreamParser
{
    public static IEnumerable<AgentEvent> Parse(string line) => Read(line) is { } m ? Parse(m) : [];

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
            case "stream_event" when Str(m["parent_tool_use_id"]) is null
                                     && m["event"] is JsonObject ev && Str(ev["type"]) == "content_block_delta"
                                     && ev["delta"] is JsonObject delta && Str(delta["type"]) == "text_delta"
                                     && Str(delta["text"]) is { Length: > 0 } piece:
                yield return new AssistantDelta(Str(m["api_message_id"]) ?? "", Number(ev["index"]) is { } at ? (int)at : 0, piece);
                break;
            case "result":
                var text = Str(m["result"]) is { Length: > 0 } said ? said
                    : string.Join(" ", (m["errors"] as JsonArray ?? []).Select(Str).OfType<string>());
                yield return new TurnFinished((bool?)m["is_error"] ?? false, text, (double?)m["total_cost_usd"])
                {
                    Totals = ModelTokens.FromModelUsage(m["modelUsage"]),
                    NoTurn = IsNoTurn(m),
                };
                break;
        }
    }

    public static bool IsNoTurn(JsonObject m) =>
        !((bool?)m["is_error"] ?? false) && Number(m["num_turns"]) == 0
        && m["origin"] is JsonObject origin && Str(origin["kind"]) == "task-notification";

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

public sealed class AgentSession : IAsyncDisposable
{
    IAgentProcess _proc;
    readonly IAgentLauncher _launcher;
    readonly AgentLaunch _launch;
    List<string>? _replay = [];
    readonly Lock _replayLock = new();
    readonly Lock _writeLock = new();
    readonly Lock _launchLock = new();
    bool _closing;
    int _relaunches;
    volatile bool _relaunching;
    IDisposable? _group;

    static readonly HashSet<string> PipelinePrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "tail.exe", "sleep.exe", "cat.exe", "tee.exe", "grep.exe", "head.exe", "sed.exe", "gawk.exe", "awk.exe",
        "sort.exe", "uniq.exe", "wc.exe", "cut.exe", "tr.exe", "less.exe", "yes.exe",
    };
    public static bool IsLeftBehind(string name) =>
        name.Equals("Darg.Desktop.exe", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Darg.Desktop.Tests.exe", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("emulator.exe", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("qemu-system-", StringComparison.OrdinalIgnoreCase) ||
        PipelinePrograms.Contains(name);

    readonly StringBuilder _stderr = new();
    readonly TokenTally _tally = new();
    readonly System.Collections.Concurrent.BlockingCollection<string> _outbox = new();
    readonly TaskCompletionSource _written = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Task _writer => _written.Task;
    int _nextId;

    Action<AgentEvent>? _event;
    SessionExited? _couldntStart;
    readonly Lock _eventLock = new();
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
    public bool Running => !_starting.IsCompleted || _starting.Result && (_relaunching || !_proc.HasExited);
    public AgentTimings? Timings { get; private set; }
    TimeProvider _clock = TimeProvider.System;
    public DateTime StartedAt { get; private set; } = TimeProvider.System.GetUtcNow().UtcDateTime;

    AgentSession(IAgentLauncher launcher, AgentLaunch launch) { _launcher = launcher; _launch = launch; _proc = launcher.Create(launch); Cwd = launch.WorkingDirectory ?? ""; }

    public void CarryTokens(IEnumerable<ModelTokens> totals) => _tally.CarryOn(totals);

    public void Retime(AgentTimings timings)
    {
        var was = Timings;
        Timings = timings;
        was?.Note($"spare taken by {timings.AgentId}");
        timings.Note($"took spare session {was?.AgentId ?? "?"} (started {(_clock.GetUtcNow().UtcDateTime - StartedAt).TotalSeconds:0.0} s ago)");
    }

    public static AgentSession Start(string cwd, string? model = null, IEnumerable<string>? extraArgs = null, string? apiUrl = null, AgentTimings? timings = null, IAgentLauncher? launcher = null, TimeProvider? clock = null)
    {
        launcher ??= AgentLaunchers.Real;
        var claude = launcher.FindClaude() ?? throw new FileNotFoundException("Couldn't find claude. Set CLAUDE_PATH or put it on PATH.");
        var args = new List<string> { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
                                      "--include-partial-messages", "--permission-prompt-tool", "stdio" };
        args.AddRange(AgentShell.Args);
        if (model is not null) { args.Add("--model"); args.Add(model); }
        args.AddRange(extraArgs ?? []);
        var env = new Dictionary<string, string?>();
        foreach (var (k, v) in AgentShell.Env) env[k] = v;
        if (apiUrl is not null) env["DARG_API"] = apiUrl;
        return Run(new AgentLaunch(claude, cwd, args, env, OnSharedConsole: true, NoBuildNodeReuse: true), timings, launcher, clock);
    }

    public static AgentSession Run(AgentLaunch launch, AgentTimings? timings = null, IAgentLauncher? launcher = null, TimeProvider? clock = null)
    {
        var s = new AgentSession(launcher ?? AgentLaunchers.Real, launch) { Timings = timings, _clock = clock ?? TimeProvider.System };
        var proc = s._proc;
        s._starting = Task.Run(() =>
        {
            var spawn = Stopwatch.StartNew();
            s.StartedOnThread = Environment.CurrentManagedThreadId;
            try { proc.Start(); }
            catch (AgentStartException e)
            {
                s.CouldntStart($"Couldn't start Claude: {e.Message}");
                return false;
            }
            s.StartedAt = s._clock.GetUtcNow().UtcDateTime;
            timings?.ProcessStarted(spawn.Elapsed, launch.Args.Count, launch.HasArg("--resume"));
            s.Attach(proc);
            Pipes.Start("agent in", s.WriteLoop);
            return true;
        });
        s.SendRaw(new JsonObject { ["type"] = "control_request", ["request_id"] = "init", ["request"] = new JsonObject { ["subtype"] = "initialize" } });
        return s;
    }
    Task<bool> _starting = Task.FromResult(false);
    internal Task<bool> Starting => _starting;
    internal int StartedOnThread { get; private set; }

    void Attach(IAgentProcess proc)
    {
        _group = proc.WatchLeftovers(IsLeftBehind);
        var errors = Pipes.ReadLines(proc.Error, l => { lock (_stderr) _stderr.AppendLine(l); }, "agent err");
        Pipes.Start("agent out", () => ReadLoop(proc, errors));
    }

    void ReadLoop(IAgentProcess proc, Task errors)
    {
        string? line;
        var said = false;
        while ((line = ReadOut(proc)) is not null)
        {
            if (!said) { said = true; lock (_replayLock) _replay = null; }
            try { ReadLine(line); }
            catch (Exception e) { Pipes.Fail("agent out", e); }
        }
        proc.WaitForExit();
        try { errors.Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException) { }
        string err; lock (_stderr) err = _stderr.ToString();
        if (!said && StartFailure.Is(proc.ExitCode, null, err) && Relaunch()) return;
        Timings?.Exited(proc.ExitCode);
        Raise(new SessionExited(proc.ExitCode, err));
    }

    static int Relaunches => StartFailure.Pauses.Length;

    bool Relaunch()
    {
        if (_relaunches >= Relaunches) return false;
        _relaunching = true;
        try
        {
            var dead = _proc;
            var code = dead.ExitCode;
            Thread.Sleep(StartFailure.Pauses[_relaunches++]);
            Timings?.Note($"claude died before it started ({SyncRound.ExitText(code)}); starting it again");
            var proc = _launcher.Create(_launch);
            lock (_writeLock)
            {
                string[] again;
                lock (_replayLock) again = _replay?.ToArray() ?? [];
                lock (_launchLock)
                {
                    if (_closing) return false;
                    try { proc.Start(); }
                    catch (AgentStartException) { return false; }
                    StartedAt = _clock.GetUtcNow().UtcDateTime;
                    lock (_stderr) _stderr.Clear();
                    Attach(proc);
                    _proc = proc;
                }
                try { foreach (var l in again) proc.WriteLine(l); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
            dead.Dispose();
            return true;
        }
        finally { _relaunching = false; }
    }

    void ReadLine(string line)
    {
        if (StreamParser.Read(line) is not { } m) return;
        Timings?.Saw(m);
        foreach (var parsed in StreamParser.Parse(m))
        {
            var e = parsed is TurnFinished f ? f with { Used = _tally.Turn(f.Totals) } : parsed;
            if (e is SessionStarted st) SessionId = st.SessionId;
            if (e is UsageLimited u) UsageMeter.Shared.Report(u);
            Raise(e);
        }
    }

    void SendRaw(JsonObject msg)
    {
        try { _outbox.Add(msg.ToJsonString()); }
        catch (InvalidOperationException) { }
    }

    static string? ReadOut(IAgentProcess proc)
    {
        try { return proc.Output.ReadLine(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { return null; }
    }

    void WriteLoop()
    {
        try
        {
            foreach (var line in _outbox.GetConsumingEnumerable())
                lock (_writeLock)
                {
                    bool kept;
                    lock (_replayLock) { _replay?.Add(line); kept = _replay is not null; }
                    try { _proc.WriteLine(line); }
                    catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { if (!kept) break; }
                }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        finally { _written.TrySetResult(); }
    }

    public void Send(string text, IEnumerable<string>? imagePaths = null)
    {
        var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } };
        foreach (var p in imagePaths ?? [])
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = MediaType(p), ["data"] = Convert.ToBase64String(AgentStoreSeams.Files.ReadAllBytes(p)) },
            });
        SendRaw(new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = content } });
        Timings?.Sent();
    }

    public void Allow(string requestId, JsonObject input) => Respond(requestId,
        new JsonObject { ["behavior"] = "allow", ["updatedInput"] = input.DeepClone() });

    public void Deny(string requestId, string message) => Respond(requestId,
        new JsonObject { ["behavior"] = "deny", ["message"] = message });

    public void Answer(string requestId, JsonObject input, IReadOnlyDictionary<string, string> answers)
    {
        var withAnswers = (JsonObject)input.DeepClone();
        var a = new JsonObject();
        foreach (var (q, v) in answers) a[q] = v;
        withAnswers["answers"] = a;
        Allow(requestId, withAnswers);
    }

    public void Interrupt() => SendRaw(new JsonObject
    {
        ["type"] = "control_request", ["request_id"] = $"int-{Interlocked.Increment(ref _nextId)}",
        ["request"] = new JsonObject { ["subtype"] = "interrupt" },
    });

    public void SetModel(string model) => Control(new JsonObject
    {
        ["subtype"] = "set_model", ["model"] = model == AgentChoices.Default ? null : model,
    });

    public void SetEffort(string effort) => Control(new JsonObject
    {
        ["subtype"] = "apply_flag_settings",
        ["settings"] = new JsonObject { ["effortLevel"] = effort == AgentChoices.Default ? null : effort },
    });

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
        _outbox.CompleteAdding();
        lock (_launchLock) _closing = true;
        if (!await _starting) { _proc.Dispose(); _outbox.Dispose(); return; }
        try { await _writer.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException) { _proc.Kill(); }
        try { _proc.CloseInput(); } catch (Exception e) when (e is InvalidOperationException or IOException) { }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException) { _proc.Kill(); }
        _group?.Dispose();
        _proc.Dispose();
        _outbox.Dispose();
    }
}
