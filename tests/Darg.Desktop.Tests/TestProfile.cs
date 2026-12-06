using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Desktop.Tests;

/// <summary>Where one integration test's time went (WOR-0360): every <see cref="DargApp"/> keeps one, and on Dispose writes
/// it as <c>profile.json</c> in the test's folder, which <c>python tools/perf/test-profile.py --waits</c> sums across a run.
/// It times the test from Make to Dispose, Start, each <see cref="DargApp.Until"/> / <see cref="DargApp.Wait"/> by what it
/// waited for, the <see cref="DargApp.Settle"/>s outside them, and counts fake claude's starts and messages. With
/// <c>DARG_TEST_PROFILE=1</c> it also points <c>GIT_TRACE2_EVENT</c> at the test's folder, so every git process (the test's,
/// the fixture's and the app's alike) leaves a trace, and sums them by command (off by default: the traces cost writes).</summary>
public sealed class TestProfile
{
    /// <summary>The profile of the app made last: Wait and Settle are static, and a process runs one test at a time.</summary>
    public static TestProfile? Current { get; private set; }

    /// <summary>Whether git traces are taken (<c>DARG_TEST_PROFILE=1</c>, read once).</summary>
    public static readonly bool Traces = Environment.GetEnvironmentVariable("DARG_TEST_PROFILE") == "1";

    readonly string _folder;
    readonly string _test;
    readonly Stopwatch _life = Stopwatch.StartNew();
    readonly List<(string What, double Ms)> _waits = [];
    double _settleMs, _startMs;
    int _depth;

    public TestProfile(string test, string folder)
    {
        _test = test;
        _folder = folder;
        Current = this;
        if (Traces)
        {
            var dir = Directory.CreateDirectory(Path.Combine(folder, "git-trace")).FullName;
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", dir);
        }
    }

    public void Started(double ms) => _startMs += ms;

    /// <summary>Time a wait for a condition; settles inside it aren't counted again.</summary>
    public IDisposable Waiting(string what)
    {
        _depth++;
        var clock = Stopwatch.StartNew();
        return new Done(() =>
        {
            _depth--;
            lock (_waits) _waits.Add((what, clock.Elapsed.TotalMilliseconds));
        });
    }

    public void Settled(double ms) { if (_depth == 0) _settleMs += ms; }

    sealed class Done(Action end) : IDisposable { public void Dispose() => end(); }

    /// <summary>Write profile.json, and stop the git traces going into this folder.</summary>
    public void Write(int claudeStarts, int claudeMessages)
    {
        if (Current == this) Current = null;
        if (Traces) Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", null);
        try
        {
            var waits = new JsonArray();
            lock (_waits)
                foreach (var g in _waits.GroupBy(w => w.What).OrderByDescending(g => g.Sum(w => w.Ms)))
                    waits.Add(new JsonObject { ["what"] = g.Key, ["ms"] = Math.Round(g.Sum(w => w.Ms)), ["n"] = g.Count() });
            var json = new JsonObject
            {
                ["test"] = _test,
                ["ms"] = Math.Round(_life.Elapsed.TotalMilliseconds),
                ["startMs"] = Math.Round(_startMs),
                ["waitMs"] = Math.Round(_waits.Sum(w => w.Ms)),
                ["settleMs"] = Math.Round(_settleMs),
                ["waits"] = waits,
                ["claudeStarts"] = claudeStarts,
                ["claudeMessages"] = claudeMessages,
            };
            if (Traces) json["git"] = GitTraces(Path.Combine(_folder, "git-trace"));
            File.WriteAllText(Path.Combine(_folder, "profile.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception) { } // a profile is never worth failing a test over
    }

    /// <summary>git's subcommand in its arguments: past <c>-C dir</c>, <c>-c key=value</c> and other options.</summary>
    static string Subcommand(List<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] is "-C" or "-c" or "--git-dir" or "--work-tree") { i++; continue; }
            if (!args[i].StartsWith('-')) return args[i];
        }
        return "?";
    }

    /// <summary>Each top-level git process's run time (its trace's exit <c>t_abs</c>) summed by subcommand.</summary>
    static JsonObject GitTraces(string dir)
    {
        var by = new Dictionary<string, (int N, double Ms)>();
        int count = 0; double total = 0;
        if (Directory.Exists(dir))
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                string? sid = null, cmd = null; double? secs = null;
                try
                {
                    foreach (var line in File.ReadLines(file))
                    {
                        var e = JsonNode.Parse(line);
                        var ev = (string?)e?["event"];
                        sid ??= (string?)e?["sid"];
                        if (ev == "start" && e?["argv"] is JsonArray argv)
                            cmd = Subcommand(argv.Skip(1).Select(a => (string?)a ?? "").ToList());
                        else if (ev == "exit") secs = (double?)e?["t_abs"];
                    }
                }
                catch (Exception) { continue; }
                if (sid is null || sid.Contains('/') || secs is null) continue; // a child of another git is counted in its parent
                count++; total += secs.Value * 1000;
                var key = cmd ?? "?";
                by[key] = by.TryGetValue(key, out var v) ? (v.N + 1, v.Ms + secs.Value * 1000) : (1, secs.Value * 1000);
            }
        var cmds = new JsonObject();
        foreach (var (k, v) in by.OrderByDescending(kv => kv.Value.Ms)) cmds[k] = new JsonObject { ["n"] = v.N, ["ms"] = Math.Round(v.Ms) };
        return new JsonObject { ["processes"] = count, ["ms"] = Math.Round(total), ["commands"] = cmds };
    }
}
