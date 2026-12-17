
namespace Darg.Core.Git;

public sealed record GitResult(int Code, string Output, string Error, bool TimedOut = false)
{
    public bool Ok => Code == 0;

    public string Text => (Output + Error).Trim();

    public bool DidNotRun => TimedOut || StartFailure.Is(Code, Output, Error);
}

public sealed class GitClient(IGit git)
{
    public IGit Git => git;

    public GitClient With(IGit other) => other == git ? this : new GitClient(other);

    public GitResult Run(string dir, params string[] args) => RunWith(dir, GitRunner.DefaultTimeout, null, null, args);

    public GitResult Run(string dir, TimeSpan timeout, params string[] args) => RunWith(dir, timeout, null, null, args);

    public GitResult RunWithInput(string dir, TimeSpan timeout, string? input, params string[] args) => RunWith(dir, timeout, null, input, args);

    public GitResult RunWith(string dir, TimeSpan timeout, IReadOnlyDictionary<string, string>? env, string? input, params string[] args) =>
        Bytes(dir, timeout, env, input, args).ToResult();

    public GitOutput Bytes(string dir, TimeSpan timeout, IReadOnlyDictionary<string, string>? env, string? input, params string[] args)
    {
        GitRunner.Note(args);
        return git.Run(dir, args, timeout, env, input);
    }

    public GitResult Read(string dir, TimeSpan timeout, params string[] args)
    {
        var r = Run(dir, timeout, args);
        if (!r.DidNotRun) return r;
        if (r.TimedOut)
        {
            Thread.Sleep(GitRunner.ReadRetry);
            return Run(dir, timeout, args);
        }
        foreach (var pause in StartFailure.Pauses)
        {
            Thread.Sleep(pause);
            r = Run(dir, timeout, args);
            if (!r.DidNotRun) break;
        }
        return r;
    }
}

public static class GitRunner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan ReadRetry = TimeSpan.FromSeconds(1);

    static readonly GitClient Real = new(ProcessGit.Shared);

    public static GitClient Default => Real;
    [ThreadStatic] internal static List<string[]>? Started;

    internal static void Note(IEnumerable<string> args) => Started?.Add([.. args]);

    [ThreadStatic] internal static List<(int Pid, DateTime Start, string[] Args)>? Processes;
}