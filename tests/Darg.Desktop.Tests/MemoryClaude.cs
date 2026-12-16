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
/// tool step, and FAKE_VERDICT PASS|FAIL in a prompt ends that process's turns with a VERDICT line. The tests whose point is
/// the stream-json protocol, or a start path, keep using tools/perf/fake_claude.py.</summary>
public sealed class MemoryClaude
{
    const string Init = """{"type":"system","subtype":"init","session_id":"mem-{0}","model":"haiku","cwd":"."}""";
    const string Done = """{"type":"result","subtype":"success","is_error":false,"result":"all done","total_cost_usd":0.01}""";

    readonly Lock _lock = new();
    readonly List<string> _prompts = [];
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
            var said = false;
            string? verdict = null; // FAKE_VERDICT PASS|FAIL, kept for the process's later turns as fake_claude keeps it
            var steps = 0;
            p.OnLine = (q, line) =>
            {
                var text = TextOf(line);
                if (text is null) return;
                Turns? hold;
                lock (_lock) { _prompts.Add(text); hold = _hold; }
                if (Regex.Match(text, "FAKE_VERDICT (PASS|FAIL)") is { Success: true } v) verdict = v.Groups[1].Value;
                if (!said) { said = true; q.Say(Init.Replace("{0}", session)); }
                void Finish()
                {
                    if (verdict is not null)
                        q.Say(JsonSerializer.Serialize(new { type = "assistant", message = new { content = new[] { new { type = "text", text = "Checked the work.\n\nVERDICT: " + verdict } } } }));
                    q.Say(Done);
                }
                if (hold is null) { Finish(); return; }
                // mid-turn: a step has been taken (a tool call and its result), as a turn the cut-off tests catch has
                var id = "t" + Interlocked.Increment(ref steps);
                q.Say(JsonSerializer.Serialize(new { type = "assistant", message = new { content = new[] { new { type = "tool_use", id, name = "Read", input = new { file_path = "src/File.cs" } } } } }));
                q.Say(JsonSerializer.Serialize(new { type = "user", message = new { content = new[] { new { type = "tool_result", tool_use_id = id, content = "x" } } } }));
                hold.Add(Finish);
            };
        };
        app.Memory = this;
        if (app.HasWindow) Install(app.Main);
    }

    /// <summary>Make this the launcher of a (re)opened app: <see cref="DargApp.Start"/> does it for every window after the first.</summary>
    internal void Install(MainViewModel main) => main.AgentLauncher = Launcher;

    /// <summary>The text of a user message line, null for any other.</summary>
    static string? TextOf(string line)
    {
        try
        {
            if (JsonNode.Parse(line) is not JsonObject o || (string?)o["type"] != "user") return null;
            return (string?)o["message"]?["content"]?[0]?["text"];
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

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

        internal void Add(Action finish)
        {
            bool now;
            lock (_waiting) { now = _released; if (!now) _waiting.Add(finish); }
            if (now) finish();
        }

        /// <summary>Their turns end, and any message sent to a held agent later is answered at once.</summary>
        public void Release()
        {
            Action[] all;
            lock (_waiting) { _released = true; all = [.. _waiting]; _waiting.Clear(); }
            foreach (var finish in all) finish();
        }

        public void Dispose() => Release();
    }
}
