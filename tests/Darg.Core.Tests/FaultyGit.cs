using Darg.Core;

namespace Darg.Core.Tests;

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

    public bool IsRepo(string root) => _inner.IsRepo(root);

    public FaultyGit Die(string command, int times, params string[] with) { lock (_gate) _rules.Add(new(command, false, times, with, null)); return this; }

    public FaultyGit Fail(string command, int times, int code, string said) { lock (_gate) _rules.Add(new(command, false, times, [], null, new GitOutput(code, [], said))); return this; }

    public FaultyGit Hang(string command, int times, Action? before = null) { lock (_gate) _rules.Add(new(command, true, times, [], before)); return this; }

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
