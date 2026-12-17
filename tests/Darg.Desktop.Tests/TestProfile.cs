using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Desktop.Tests;

public sealed class TestProfile
{
    public static TestProfile? Current { get; private set; }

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
        catch (Exception) { }
    }

    static string Subcommand(List<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] is "-C" or "-c" or "--git-dir" or "--work-tree") { i++; continue; }
            if (!args[i].StartsWith('-')) return args[i];
        }
        return "?";
    }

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
                if (sid is null || sid.Contains('/') || secs is null) continue;
                count++; total += secs.Value * 1000;
                var key = cmd ?? "?";
                by[key] = by.TryGetValue(key, out var v) ? (v.N + 1, v.Ms + secs.Value * 1000) : (1, secs.Value * 1000);
            }
        var cmds = new JsonObject();
        foreach (var (k, v) in by.OrderByDescending(kv => kv.Value.Ms)) cmds[k] = new JsonObject { ["n"] = v.N, ["ms"] = Math.Round(v.Ms) };
        return new JsonObject { ["processes"] = count, ["ms"] = Math.Round(total), ["commands"] = cmds };
    }
}
