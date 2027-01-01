using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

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
            if (p.Launch.Args.SequenceEqual(Haiku.Args))
            {
                p.OnInputClosed = q => { q.Say("""{"type":"result","is_error":true,"result":""}"""); q.Exit(0); };
                return;
            }
            var args = p.Launch.Args;
            var at = args.ToList().IndexOf("--resume");
            var session = at >= 0 && at + 1 < args.Count ? args[at + 1] : "mem-" + Interlocked.Increment(ref _ids);
            var agent = new Scripted(session);
            p.OnLine = (q, line) => OnLine(q, agent, line);
        };
        app.Memory = this;
        if (app.HasWindow) Install(app.Main);
    }

    internal void Install(MainViewModel main) => main.AgentLauncher = Launcher;

    sealed class Scripted(string session)
    {
        public string Session { get; } = session;
        public bool Said;
        public string? Verdict;
        public bool NoEvidence, NoEvidenceEver;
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
            case "control_response":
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

    void Turn(FakeAgentProcess q, Scripted a, string text)
    {
        if (Regex.Match(text, "FAKE_VERDICT (PASS|FAIL|INCONCLUSIVE)") is { Success: true } v) a.Verdict = v.Groups[1].Value;
        if (text.Contains("FAKE_NOEVIDENCE_ALWAYS")) a.NoEvidenceEver = true;
        else if (text.Contains("FAKE_NOEVIDENCE")) a.NoEvidence = true;
        if (Regex.Match(text, @"FAKE_LIMIT (-?\d+)") is { Success: true } limit)
        {
            var resets = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + long.Parse(limit.Groups[1].Value);
            q.Say("{\"type\":\"rate_limit_event\",\"rate_limit_info\":{\"status\":\"rejected\",\"resetsAt\":" + resets + ",\"rateLimitType\":\"five_hour\"}}");
            var at = DateTimeOffset.FromUnixTimeSeconds(resets).LocalDateTime.ToString("h:mmtt").ToLowerInvariant();
            q.Say(new JsonObject { ["type"] = "result", ["subtype"] = "success", ["is_error"] = true, ["num_turns"] = 1, ["total_cost_usd"] = 0.0,
                ["result"] = "You've hit your 5-hour limit - resets " + at }.ToJsonString());
            return;
        }
        if (text.Contains("FAKE_ERROR"))
        {
            q.Say(new JsonObject { ["type"] = "result", ["subtype"] = "error_during_execution", ["is_error"] = true, ["num_turns"] = 1, ["total_cost_usd"] = 0.0, ["result"] = "boom" }.ToJsonString());
            return;
        }
        if (text.Contains("FAKE_OWNRUN"))
        {
            var id = "t" + Interlocked.Increment(ref a.Steps);
            q.Say(JsonSerializer.Serialize(new { type = "assistant", message = new { content = new[] { new { type = "tool_use", id, name = "PowerShell", input = new { command = "pwsh -File tools/test.ps1 -Area sync", description = "Run the sync tests" } } } } }));
            q.Say(JsonSerializer.Serialize(new { type = "user", message = new { content = new[] { new { type = "tool_result", tool_use_id = id, is_error = true, content = "Total tests: 3\n  Passed Alpha [1 ms]\n  Passed Beta [1 ms]\n  Failed Gamma [2 ms]\nExit code 1" } } } }));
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
            if (a.Verdict is not null)
            {
                var proof = a.NoEvidence || a.NoEvidenceEver ? "" : "\n\n## Evidence\n### Checked\n- [ran] `dotnet test` printed Passed; the card required the tests to pass\n### Not checked\n- None";
                a.NoEvidence = false;
                Say(q, "Checked the work." + proof + "\n\nVERDICT: " + a.Verdict);
            }
            q.Say(Done);
        }
        if (hold is null) { End(); return; }
        var id = "t" + Interlocked.Increment(ref a.Steps);
        q.Say(JsonSerializer.Serialize(new { type = "assistant", message = new { content = new[] { new { type = "tool_use", id, name = "Read", input = new { file_path = "src/File.cs" } } } } }));
        q.Say(JsonSerializer.Serialize(new { type = "user", message = new { content = new[] { new { type = "tool_result", tool_use_id = id, content = "x" } } } }));
        hold.Add(End);
    }

    static void Say(FakeAgentProcess q, string text) =>
        q.Say(new JsonObject { ["type"] = "assistant", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) } }.ToJsonString());

    void Ask(FakeAgentProcess q, Scripted a, string tool, JsonObject input, Action<JsonNode?> then)
    {
        string rid;
        lock (_lock) { rid = $"{(tool == "Bash" ? "perm" : "ask")}-{a.Session}-{++a.Asks}"; a.Waiting[rid] = then; }
        var request = new JsonObject { ["subtype"] = "can_use_tool", ["tool_name"] = tool, ["input"] = input, ["tool_use_id"] = "t" + rid };
        if (tool != "Bash") request["requires_user_interaction"] = true;
        q.Say(new JsonObject { ["type"] = "control_request", ["request_id"] = rid, ["request"] = request }.ToJsonString());
    }

    public IReadOnlyList<string> Answers() { lock (_lock) return [.. _answers]; }

    public IReadOnlyList<string> Prompts() { lock (_lock) return [.. _prompts]; }

    public IReadOnlyList<FakeAgentProcess> Agents => [.. Launcher.Made.Where(p => !p.Launch.Args.SequenceEqual(Haiku.Args))];

    public int Starts => Agents.Count;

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

        public void Release()
        {
            Action[] all;
            lock (_waiting) { _released = true; all = [.. _waiting]; _waiting.Clear(); }
            foreach (var end in all) end();
        }

        public void Dispose() => Release();
    }
}
