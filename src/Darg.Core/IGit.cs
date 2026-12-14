using System.Text;

namespace Darg.Core.Git;

/// <summary>What one git process gave back, before anything reads it as text: its exit code (-1 when it never ran or was
/// ended for running past its time), standard output as the bytes git wrote (a blob is not text), standard error (or why
/// it never ran), and whether it was ended for running past its time.</summary>
public sealed record GitOutput(int Code, byte[] Stdout, string Stderr, bool TimedOut = false)
{
    public static GitOutput Text(int code, string stdout, string stderr = "", bool timedOut = false) =>
        new(code, Encoding.UTF8.GetBytes(stdout), stderr, timedOut);

    public string StdoutText => Encoding.UTF8.GetString(Stdout);

    public GitResult ToResult() => new(Code, StdoutText, Stderr, TimedOut);
}

/// <summary>The one way anything in Darg starts git (WOR-0490). The seam the git features own: an adapter
/// (<c>Adapters/ProcessGit</c>) starts the process, a fake answers in memory, and the one timeout and retry policy lives in
/// <see cref="GitClient"/> on top, so no feature starts git itself.</summary>
public interface IGit
{
    /// <summary>Runs <c>git &lt;args&gt;</c> in <paramref name="dir"/>, writing <paramref name="input"/> to its stdin when
    /// given (closed at once otherwise), with <paramref name="env"/> set for this call only, and ending it if it runs past
    /// <paramref name="timeout"/>. Never throws for a git that isn't there or a folder that isn't: that is a -1.</summary>
    GitOutput Run(string dir, IReadOnlyList<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null, string? input = null);
}
