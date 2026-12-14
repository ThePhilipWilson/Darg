using System.Text.Json.Nodes;
using Darg.Core;
using Darg.Core.Tests;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0492: agents with no claude process. Installs a <see cref="FakeAgentLauncher"/> in the app whose claude answers
/// each message at once (a turn that ends well), or, between <see cref="Hold"/> and the hold's <see cref="Turns.Release"/>,
/// starts it and ends nothing, so a test can catch an agent mid-turn. <see cref="Prompts"/> and <see cref="Starts"/> read
/// what the real fake_claude's log gives (<see cref="DargApp.Prompts"/>, its "start" lines). The tests whose point is the
/// stream-json protocol, or a start path, keep using tools/perf/fake_claude.py.</summary>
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
            var id = Interlocked.Increment(ref _ids);
            var said = false;
            p.OnLine = (q, line) =>
            {
                var text = TextOf(line);
                if (text is null) return;
                Turns? hold;
                lock (_lock) { _prompts.Add(text); hold = _hold; }
                if (!said) { said = true; q.Say(Init.Replace("{0}", id.ToString())); }
                if (hold is null) q.Say(Done); else hold.Add(q);
            };
        };
        app.Main.AgentLauncher = Launcher;
    }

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
        readonly List<FakeAgentProcess> _waiting = [];
        bool _released;

        internal void Add(FakeAgentProcess p)
        {
            bool now;
            lock (_waiting) { now = _released; if (!now) _waiting.Add(p); }
            if (now) p.Say(Done);
        }

        /// <summary>Their turns end, and any message sent to a held agent later is answered at once.</summary>
        public void Release()
        {
            FakeAgentProcess[] all;
            lock (_waiting) { _released = true; all = [.. _waiting]; _waiting.Clear(); }
            foreach (var p in all) p.Say(Done);
        }

        public void Dispose() => Release();
    }
}
