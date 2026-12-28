using System.Globalization;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Darg.Core.Agents;

public sealed class AgentTimings
{
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly object _lock = new();
    readonly Action<string>? _sink;
    readonly bool _toFile;
    readonly string? _logFile;
    readonly IFileStore? _files;

    public string AgentId { get; }

    int _turn;
    bool _inTurn;
    int _queued;
    TimeSpan? _queuedAt;
    TimeSpan _turnAt;
    TimeSpan? _pickStart, _pickTook, _initAt, _reply, _streamed, _tool, _result;
    string? _toolName;
    bool _described, _thinking;
    int _turnsShown;
    bool _textShown;
    TimeSpan _lagMax;

    public string LastTurn { get; private set; } = "";

    public AgentTimings(string agentId, Action<string>? sink = null, bool toFile = true, string? logFile = null, IFileStore? files = null) { AgentId = agentId; _sink = sink; _toFile = toFile; _logFile = logFile; _files = files; }

    TimeSpan Now => _clock.Elapsed;
    static string S(TimeSpan t) => $"{t.TotalSeconds:0.00} s";

    void Mark(string what)
    {
        var at = Now;
        var turn = _inTurn ? $" turn {_turn} +{S(at - _turnAt)}" : "";
        var line = $"{TimeProvider.System.GetLocalNow():yyyy-MM-dd HH:mm:ss.fff} {AgentId} +{S(at)}{turn} · {what}";
        _sink?.Invoke(line);
        if (_toFile && _logFile is { } file && _files is { } files) Writer.Add(files, file, line);
    }

    public void PickStarted() { lock (_lock) { _pickStart = Now; Mark("model pick start"); } }

    public void PickEnded(string? profile, string? why)
    {
        lock (_lock)
        {
            _pickTook = _pickStart is { } s ? Now - s : null;
            if (_pickTook is { } took) TimingLedger.Shared.Record("agent start: model pick", took);
            Mark($"model pick end{(_pickTook is { } t ? $" ({S(t)})" : "")} · {(profile is null ? "none, own settings" : $"{profile}: {why}")}");
        }
    }

    public void ProcessStarted(TimeSpan spawn, int args, bool resume = false) =>
        Locked(() =>
        {
            TimingLedger.Shared.Record("agent start: process spawn", spawn);
            Mark($"process start (spawn {spawn.TotalMilliseconds:0} ms, {args} args{(resume ? ", resume" : "")})");
        });

    public void Describe(string kind) => Locked(() =>
    {
        if (_described) return;
        _described = true;
        Mark($"agent {kind}");
    });

    public void Shown(AgentEvent e, TimeSpan lag) => Locked(() =>
    {
        if (lag > _lagMax) _lagMax = lag;
        switch (e)
        {
            case AssistantText or AssistantDelta when !_textShown:
                _textShown = true;
                Mark($"first text shown ({lag.TotalMilliseconds:0} ms after it was read)");
                break;
            case TurnFinished { NoTurn: false }:
                _turnsShown++;
                Mark($"turn {_turnsShown} shown ({lag.TotalMilliseconds:0} ms after it was read, the turn's longest wait {_lagMax.TotalMilliseconds:0} ms)");
                _textShown = false;
                _lagMax = TimeSpan.Zero;
                break;
        }
    });

    void Locked(Action a) { lock (_lock) a(); }

    public void Note(string what) => Locked(() => Mark(what));

    public void Sent()
    {
        lock (_lock)
        {
            if (_inTurn) { _queued++; Mark("message sent mid-turn"); return; }
            _queuedAt = null;
            _queued = 0;
            BeginTurn("message sent");
        }
    }

    void BeginTurn(string what, TimeSpan? at = null)
    {
        _turn++;
        _inTurn = true;
        _turnAt = at ?? Now;
        _reply = _streamed = _tool = _result = null;
        _toolName = null;
        _thinking = false;
        Mark(what);
    }

    public void Answered(string requestId) { lock (_lock) Mark($"permission answered ({requestId})"); }

    public void Exited(int code) { lock (_lock) { _inTurn = false; Mark($"process exit {code}"); } }

    public void Saw(JsonObject m)
    {
        lock (_lock)
        {
            var type = Str(m["type"]);
            var subtype = Str(m["subtype"]);
            if (_queuedAt is { } queued && !_inTurn
                && (type is "assistant" or "result" || type == "system" && subtype is "init" or "thinking_tokens" or "hook_started"))
            {
                _queuedAt = null;
                _queued--;
                BeginTurn("next message's turn", queued);
            }
            switch (type)
            {
                case "control_response" when Str(m["response"]?["request_id"]) == "init":
                    Mark("initialized (control)");
                    break;
                case "system" when subtype == "init":
                    _initAt ??= Now;
                    Mark("init" + McpLine(m["mcp_servers"] as JsonArray));
                    break;
                case "system" when subtype is "hook_started" or "hook_response":
                    Mark($"{(subtype == "hook_started" ? "hook start" : "hook end")} {Str(m["hook_name"]) ?? Str(m["hook_event"]) ?? "?"}"
                        + (Str(m["outcome"]) is { } o && o != "success" ? $" ({o})" : ""));
                    break;
                case "system" when subtype == "thinking_tokens":
                    if (!_thinking) { _thinking = true; Mark("thinking"); }
                    break;
                case "system" when subtype is not null and not "status":
                    Mark("system " + subtype);
                    break;
                case "assistant":
                    var content = m["message"]?["content"] as JsonArray ?? [];
                    if (_reply is null) { _reply = Now - _turnAt; Mark("first reply"); }
                    if (_tool is null && content.FirstOrDefault(c => Str(c?["type"]) == "tool_use") is { } use)
                    {
                        _tool = Now - _turnAt;
                        _toolName = Str(use["name"]);
                        Mark($"first tool call {_toolName}");
                    }
                    break;
                case "user" when _result is null && _tool is not null
                                 && (m["message"]?["content"] as JsonArray ?? []).Any(c => Str(c?["type"]) == "tool_result"):
                    _result = Now - _turnAt;
                    Mark($"first tool result ({S(_result.Value - _tool.Value)} after the call)");
                    break;
                case "stream_event" when _streamed is null && Str(m["event"]?["type"]) == "content_block_delta"
                                         && Str(m["event"]?["delta"]?["type"]) == "text_delta" && Str(m["parent_tool_use_id"]) is null:
                    _streamed = Now - _turnAt;
                    Mark("first text streamed");
                    break;
                case "control_request" when Str(m["request"]?["subtype"]) == "can_use_tool":
                    Mark($"permission asked {Str(m["request"]?["tool_name"])} ({Str(m["request_id"])})");
                    break;
                case "result" when StreamParser.IsNoTurn(m):
                    Mark("task notification taken without a turn");
                    break;
                case "result":
                    EndTurn(m);
                    break;
            }
        }
    }

    void EndTurn(JsonObject m)
    {
        var took = Now - _turnAt;
        var cli = Number(m["duration_ms"]) is { } d ? $" · Claude Code says {d / 1000:0.00} s, API {Number(m["duration_api_ms"]) / 1000 ?? 0:0.00} s" : "";
        if (Number(m["time_to_request_ms"]) is { } req) cli += $", request at {req / 1000:0.00} s";
        if (Number(m["ttft_ms"]) is { } ttft) cli += $", first token at {ttft / 1000:0.00} s";
        Mark($"turn end ({S(took)}{(_tool is { } t ? $", first tool at {S(t)}" : ", no tools")}){cli}");
        var parts = new List<string>();
        var first = _turn == 1;
        if (first && _pickTook is { } p) parts.Add($"model pick {S(p)}");
        if (first && _initAt is { } i) parts.Add($"init at {S(i)}");
        if (_tool is { } tool) parts.Add($"first tool at {S(first ? tool + _turnAt : tool)}");
        var total = first ? Now : took;
        LastTurn = S(total) + (parts.Count > 0 ? $" ({string.Join(" · ", parts)})" : "");
        _inTurn = false;
        if (_queued > 0) _queuedAt = Now;
        else _queuedAt = null;
    }

    static string McpLine(JsonArray? servers)
    {
        if (servers is null || servers.Count == 0) return "";
        var byStatus = servers.OfType<JsonObject>().GroupBy(s => Str(s["status"]) ?? "?").ToDictionary(g => g.Key, g => g.Select(s => Str(s["name"]) ?? "?").ToList());
        var sb = new StringBuilder($" · {servers.Count} mcp");
        foreach (var (status, names) in byStatus.Where(k => k.Key != "connected").OrderBy(k => k.Key))
            sb.Append(CultureInfo.InvariantCulture, $" · {status}: {string.Join(", ", names)}");
        return sb.ToString();
    }

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static double? Number(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;

    public static class Writer
    {
        static readonly Channel<(IFileStore Files, string File, string Line)> Lines = Channel.CreateUnbounded<(IFileStore, string, string)>(new UnboundedChannelOptions { SingleReader = true });
        static int _pending;
        static readonly Task Loop = Task.Run(Drain);

        public static void Add(IFileStore files, string file, string line)
        {
            _ = Loop;
            Interlocked.Increment(ref _pending);
            Lines.Writer.TryWrite((files, file, line));
        }

        public static async Task Flush(int ms = 3000, TimeProvider? time = null)
        {
            time ??= TimeProvider.System;
            var end = time.GetUtcNow().AddMilliseconds(ms);
            while (Volatile.Read(ref _pending) > 0 && time.GetUtcNow() < end) await Task.Delay(TimeSpan.FromMilliseconds(20), time);
        }

        static async Task Drain()
        {
            await foreach (var (files, file, line) in Lines.Reader.ReadAllAsync())
            {
                try
                {
                    LogKeep.Append(files, file, line + Environment.NewLine);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                finally { Interlocked.Decrement(ref _pending); }
            }
        }
    }
}
