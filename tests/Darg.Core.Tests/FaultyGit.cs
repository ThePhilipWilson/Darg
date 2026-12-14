using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>An <see cref="IGit"/> for the tests (WOR-0490) that runs the real git except where told to fail: a command can
/// die before it runs (Windows' 0xC0000142, saying nothing) or hang (answered at once as ended for taking too long), a given
/// number of times, optionally only when every one of some arguments is among them. It counts each command it was asked, so a
/// test says how often a step was tried. Replaces the Python-script gits the tests used through the static
/// <c>UseGit</c> hooks.</summary>
public sealed class FaultyGit(IGit? inner = null) : IGit
{
    public const int Died = unchecked((int)0xC0000142);

    sealed class Rule(string cmd, bool hang, int times, string[] with, Action? before, GitOutput? answer = null)
    {
        public readonly GitOutput? Answer = answer; public readonly string Cmd = cmd; public readonly bool Hang = hang; public int Times = times;
        public readonly string[] With = with; public readonly Action? Before = before;
    }

    readonly IGit _inner = inner ?? ProcessGit.Shared;
    readonly List<Rule> _rules = [];
    readonly List<string> _calls = [];
    readonly object _gate = new();

    /// <summary>Dies <paramref name="times"/> times on <paramref name="command"/> when every one of <paramref name="with"/> is among its arguments.</summary>
    public FaultyGit Die(string command, int times, params string[] with) { lock (_gate) _rules.Add(new(command, false, times, with, null)); return this; }

    /// <summary>Answers <paramref name="code"/> and <paramref name="said"/> (on stderr) <paramref name="times"/> times on <paramref name="command"/>.</summary>
    public FaultyGit Fail(string command, int times, int code, string said) { lock (_gate) _rules.Add(new(command, false, times, [], null, new GitOutput(code, [], said))); return this; }

    /// <summary>Hangs (is ended for taking too long) <paramref name="times"/> times on <paramref name="command"/>, running
    /// <paramref name="before"/> first (what a git does before it hangs, such as taking a lock).</summary>
    public FaultyGit Hang(string command, int times, Action? before = null) { lock (_gate) _rules.Add(new(command, true, times, [], before)); return this; }

    /// <summary>How many times <paramref name="command"/> was asked of it.</summary>
    public int Calls(string command) { lock (_gate) return _calls.Count(c => c == command); }

    public GitOutput Run(string dir, IReadOnlyList<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null, string? input = null)
    {
        var rest = args.ToList();
        while (rest.Count > 0 && (rest[0] == "-c" || rest[0].StartsWith("--literal", StringComparison.Ordinal) || rest[0] == "--no-optional-locks"))
            rest.RemoveRange(0, rest[0] == "-c" ? Math.Min(2, rest.Count) : 1);
        var cmd = rest.FirstOrDefault() ?? "";
        Rule? hit = null;
        lock (_gate)
        {
            _calls.Add(cmd);
            hit = _rules.FirstOrDefault(r => r.Cmd == cmd && r.Times > 0 && r.With.All(rest.Contains));
            if (hit is not null) hit.Times--;
        }
        if (hit is null) return _inner.Run(dir, args, timeout, env, input);
        hit.Before?.Invoke();
        if (hit.Answer is { } answer) return answer;
        return hit.Hang
            ? new GitOutput(-1, [], $"git {cmd} took over {timeout.TotalSeconds:0} seconds", TimedOut: true)
            : new GitOutput(Died, [], "");
    }
}
