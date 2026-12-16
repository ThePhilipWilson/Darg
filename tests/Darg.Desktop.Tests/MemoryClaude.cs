using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0492: agents with no claude process. Installs a <see cref="FakeAgentLauncher"/> in the app whose claude answers
/// each message at once (a turn that ends well), or, between <see cref="Hold"/> and the hold's <see cref="Turns.Release"/>,
/// starts it and ends nothing, so a test can catch an agent mid-turn. <see cref="Prompts"/> and <see cref="Starts"/> read
/// what the real fake_claude's log gives (<see cref="DargApp.Prompts"/>, its "start" lines). It survives
/// <see cref="DargApp.Reopen"/> (WOR-0540): a --resume carries on the session it names, a turn caught mid-turn has taken a
/// tool step. A message can script the turn as fake_claude.py's words do (WOR-0539): FAKE_ASK asks "Which board?" (an
/// AskUserQuestion) and FAKE_PERMIT asks to use Bash, each waiting for the host's answer (<see cref="Answers"/>);
/// FAKE_VERDICT PASS|FAIL ends this process's turns with a VERDICT line; FAKE_LIMIT n stops the turn on the usage limit,
/// resetting n seconds on. The tests whose point is the stream-json protocol, or a start path, keep using tools/perf/fake_claude.py.</summary>
public sealed class MemoryClaude
{
    const string Init = """{"type":"system","subtype":"init","session_id":"mem-{0}","model":"haiku","cwd":"."}""";
    const string Done = """{"type":"result","subtype":"success","is_error":false,"result":"all done","total_cost_usd":0.01}""";

    readonly Lock _lock = new();
    readonly List<string> _prompts = [];
    readonly List<string> _answers = [];
    Turns? _hold;
    int _ids;

    public FakeAgentLauncher Launcher { get; } = new();

    public MemoryClaude(DargApp app)
    {
        Launcher.OnCreate = p =>
        {
            // a one-shot question to Haiku (a model pick, a title): no answer to give, so the caller falls back at once
            if (p.Launch.Args.SequenceEqual(Haiku.Args))
            {
                p.OnInputClosed = q => { q.Say("""{"type":"result","is_error":true,"result":""}"""); q.Exit(0); };
                return;
            }
            // a --resume carries on that session, as the real CLI does; else a session of its own
            var args = p.Launch.Args;
            var at = args.ToList().IndexOf("--resume");
            var session = at >= 0 && at + 1 < args.Count ? args[at + 1] : "mem-" + Interlocked.Increment(ref _ids);
            var agent = new Scripted(session);
            p.OnLine = (q, line) => OnLine(q, agent, line);
        };
        app.Memory = this;
        if (app.HasWindow) Install(app.Main);
    }

    /// <summary>Make this the launcher of a (re)opened app: <see cref="DargApp.Start"/> does it for every window after the first.</summary>
    internal void Install(MainViewModel main) => main.AgentLauncher = Launcher;

    /// <summary>One agent's process: what its messages script that outlasts a turn, and the asks it waits on.</summary>
    sealed class Scripted(string session)
    {
        public string Session { get; } = session;
        public bool Said;
        public string? Verdict; // FAKE_VERDICT PASS|FAIL, kept for the process's later turns as fake_claude keeps it
        public int Asks, Steps;
        public readonly Dictionary<string, Action<JsonNode?>> Waiting = [];
    }

    void OnLine(FakeAgentProcess q, Scripted a, string line)
    {
        JsonObject? o;
        try { o = JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { return; }
        switch ((string?)o?["type"])
        {
            case "control_response": // the host answering an ask
                var r = o!["response"] as JsonObject;
                Action<JsonNode?>? then;
                lock (_lock) { var rid = (string?)r?["request_id"]; then = rid is not null && a.Waiting.Remove(rid, out var t) ? t : null; }
                if (then is not null)
                {
                    var answer = r!["response"]?.DeepClone();
                    lock (_lock) _answers.Add(answer?.ToJsonString() ?? "{}");
                    then(answer);
                }
                break;
            case "user":
                var text = (string?)o!["message"]?["content"]?[0]?["text"];
                if (text is null) return;
                lock (_lock) _prompts.Add(text);
                if (!a.Said) { a.Said = true; q.Say(Init.Replace("{0}", a.Session)); }
                Turn(q, a, text);
                break;
        }
    }

    /// <summary>A turn as fake_claude.py plays it from the words in the message.</summary>
    void Turn(FakeAgentProcess q, Scripted a, string text)
    {
        if (Regex.Match(text, "FAKE_VERDICT (PASS|FAIL)") is { Success: true } v) a.Verdict = v.Groups[1].Value;
        if (Regex.Match(text, @"FAKE_LIMIT (-?\d+)") is { Success: true } limit)
        {
            var resets = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + long.Parse(limit.Groups[1].Value);
            q.Say("{\"type\":\"rate_limit_event\",\"rate_limit_info\":{\"status\":\"rejected\",\"resetsAt\":" + resets + ",\"rateLimitType\":\"five_hour\"}}");
            var at = DateTimeOffset.FromUnixTimeSeconds(resets).LocalDateTime.ToString("h:mmtt").ToLowerInvariant();
            q.Say(new JsonObject { ["type"] = "result", ["subtype"] = "success", ["is_error"] = true, ["num_turns"] = 1, ["total_cost_usd"] = 0.0,
                ["result"] = "You've hit your 5-hour limit - resets " + at }.ToJsonString());
            return;
        }
        var image = Regex.Match(text, @"FAKE_ASK_IMAGE (\S+)");
        Step(q, a, text.Contains("FAKE_ASK"), text.Contains("FAKE_PERMIT"), image.Success ? image.Groups[1].Value : null);
    }

    void Step(FakeAgentProcess q, Scripted a, bool ask, bool permit, string? image)
    {
        if (ask)
        {
            Ask(q, a, "AskUserQuestion", new JsonObject
            {
                ["questions"] = new JsonArray(new JsonObject
                {
                    ["question"] = "Which board?" + (image is null ? "" : " Look at " + image), ["header"] = "Board", ["multiSelect"] = false,
                    ["options"] = new JsonArray(new JsonObject { ["label"] = "Main", ["description"] = "the inbox" },
                        new JsonObject { ["label"] = "Elsewhere", ["description"] = "another board" }),
                }),
            }, answer =>
            {
                var picked = ((answer?["updatedInput"]?["answers"] as JsonObject)?.FirstOrDefault().Value as JsonValue)?.ToString() ?? "nothing";
                Say(q, "Picked: " + picked);
                Step(q, a, false, permit, null);
            });
            return;
        }
        if (permit)
        {
            Ask(q, a, "Bash", new JsonObject { ["command"] = "echo fake", ["description"] = "Say fake" },
                answer => { Say(q, "Bash: " + (string?)answer?["behavior"]); Step(q, a, false, false, null); });
            return;
        }
        Turns? hold;
        lock (_lock) hold = _hold;
        void End()
        {
            if (a.Verdict is not null) Say(q, "Checked the work.\n\nVERDICT: " + a.Verdict);
            q.Say(Done);
        }
        if (hold is null) { End(); return; }
        // mid-turn: a step has been taken (a tool call and its result), as a turn the cut-off tests catch has
        var id = "t" + Interlocked.Increment(ref a.Steps);
        q.Say(JsonSerializer.Serialize(new { type = "assistant", message = new { content = new[] { new { type = "tool_use", id, name = "Read", input = new { file_path = "src/File.cs" } } } } }));
        q.Say(JsonSerializer.Serialize(new { type = "user", message = new { content = new[] { new { type = "tool_result", tool_use_id = id, content = "x" } } } }));
        hold.Add(End);
    }

    static void Say(FakeAgentProcess q, string text) =>
        q.Say(new JsonObject { ["type"] = "assistant", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) } }.ToJsonString());

    /// <summary>The agent asks the host to use a tool (AskUserQuestion needs the person, so it says it requires them) and goes on
    /// with <paramref name="then"/> once the host's control_response comes back.</summary>
    void Ask(FakeAgentProcess q, Scripted a, string tool, JsonObject input, Action<JsonNode?> then)
    {
        string rid;
        lock (_lock) { rid = $"{(tool == "Bash" ? "perm" : "ask")}-{a.Session}-{++a.Asks}"; a.Waiting[rid] = then; }
        var request = new JsonObject { ["subtype"] = "can_use_tool", ["tool_name"] = tool, ["input"] = input, ["tool_use_id"] = "t" + rid };
        if (tool != "Bash") request["requires_user_interaction"] = true;
        q.Say(new JsonObject { ["type"] = "control_request", ["request_id"] = rid, ["request"] = request }.ToJsonString());
    }

    /// <summary>What the host answered each ask with, as JSON, in order (fake_claude's "answered" and "permitted" log lines).</summary>
    public IReadOnlyList<string> Answers() { lock (_lock) return [.. _answers]; }

    /// <summary>What every agent was sent, in order, as <see cref="DargApp.Prompts"/> gives it.</summary>
    public IReadOnlyList<string> Prompts() { lock (_lock) return [.. _prompts]; }

    /// <summary>The agents' claude processes made so far (not the one-shot questions to Haiku).</summary>
    public IReadOnlyList<FakeAgentProcess> Agents => [.. Launcher.Made.Where(p => !p.Launch.Args.SequenceEqual(Haiku.Args))];

    /// <summary>How many agent claude processes have been made.</summary>
    public int Starts => Agents.Count;

    /// <summary>Agents sent a message from now on stay mid-turn until the returned hold is released.</summary>
    public Turns Hold()
    {
        var t = new Turns();
        lock (_lock) _hold = t;
        return t;
    }

    public sealed class Turns : IDisposable
    {
        readonly List<Action> _waiting = [];
        bool _released;

        internal void Add(Action end)
        {
            bool now;
            lock (_waiting) { now = _released; if (!now) _waiting.Add(end); }
            if (now) end();
        }

        /// <summary>Their turns end, and any message sent to a held agent later is answered at once.</summary>
        public void Release()
        {
            Action[] all;
            lock (_waiting) { _released = true; all = [.. _waiting]; _waiting.Clear(); }
            foreach (var end in all) end();
        }

        public void Dispose() => Release();
    }
}
