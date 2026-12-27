using System.Text;

namespace Darg.Core.Git;

public sealed record GitOutput(int Code, byte[] Stdout, string Stderr, bool TimedOut = false)
{
    public static GitOutput Text(int code, string stdout, string stderr = "", bool timedOut = false) =>
        new(code, Encoding.UTF8.GetBytes(stdout), stderr, timedOut);

    public string StdoutText => Encoding.UTF8.GetString(Stdout);

    public GitResult ToResult() => new(Code, StdoutText, Stderr, TimedOut);
}

public interface IGit
{
    GitOutput Run(string dir, IReadOnlyList<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null, string? input = null);

    bool IsRepo(string root);
}
