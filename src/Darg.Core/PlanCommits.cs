using System.Diagnostics;
using System.Text;

namespace Darg.Core.Planning;

public static class PlanCommits
{
    public enum Outcome { Committed, Pushed, PushFailed, Nothing, NotInGit, Never, Failed }

    public sealed record Result(Outcome Outcome, string Detail = "")
    {
        public string Text => Outcome switch
        {
            Outcome.Committed => "Committed.",
            Outcome.Pushed => "Committed and pushed.",
            Outcome.PushFailed => $"Committed, but the push failed: {Detail}",
            Outcome.NotInGit => "Not committed: the plan isn't in a git repo.",
            Outcome.Never => "Not committed: the project's rule for that folder is never.",
            Outcome.Failed => $"Not committed: {Detail}",
            _ => "",
        };
    }

    static readonly object Gate = new();
    static Task _tail = Task.CompletedTask;

    public static Task<Result> Queue(string file, string what, CommitRule? rule, IGit git)
    {
        lock (Gate)
        {
            var next = _tail.ContinueWith(_ => Commit(file, what, rule, git), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _tail = next;
            return next;
        }
    }

    public static Result Commit(string file, string what, CommitRule? rule, IGit git)
    {
        var client = GitRunner.Default.With(git);
        if (rule == CommitRule.Never) return new(Outcome.Never);
        var repo = RepoOf(file);
        if (repo is null) return new(Outcome.NotInGit);
        var rel = Path.GetRelativePath(repo, Path.GetFullPath(file)).Replace('\\', '/');
        var (code, output) = Git(client, repo, "status", "--porcelain", "--untracked-files=all", "--", rel);
        if (code != 0) return new(Outcome.Failed, Last(output));
        if (output.Trim().Length == 0) return new(Outcome.Nothing);
        (code, output) = Git(client, repo, "add", "--", rel);
        if (code != 0) return new(Outcome.Failed, Last(output));
        (code, output) = Git(client, repo, "commit", "-q", "--only", "-m", $"Design: {Path.GetFileName(file)}: {what}", "--", rel);
        if (code != 0) return new(Outcome.Failed, Last(output));
        if (rule != CommitRule.Push) return new(Outcome.Committed);
        (code, output) = Git(client, repo, "push", "-q");
        if (code != 0) { Thread.Sleep(PushRetry); (code, output) = Git(client, repo, "push", "-q"); }
        return code == 0 ? new(Outcome.Pushed) : new(Outcome.PushFailed, Last(output));
    }

    public static string? RepoOf(string file)
    {
        if (string.IsNullOrEmpty(file) || !Path.IsPathRooted(file)) return null;
        for (var d = Path.GetDirectoryName(Path.GetFullPath(file)); d is not null; d = Path.GetDirectoryName(d))
            if (Repo.IsGit(d)) return d;
        return null;
    }

    static string Last(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "git failed";

    static (int Code, string Output) Git(GitClient client, string repo, params string[] args)
    {
        var died = false;
        for (var attempt = 0; ; attempt++)
        {
            var (code, output) = Run(client, repo, args);
            if (Died(code, output) && !died) { died = true; Thread.Sleep(SyncRound.DiedRetry); continue; }
            if (code == 0 || attempt >= 10 || !output.Contains("index.lock", StringComparison.Ordinal))
                return (code, code != 0 && output.Trim().Length == 0 ? $"git exited {SyncRound.ExitText(code)} and said nothing" : output);
            Thread.Sleep(300);
        }
    }

    internal static readonly TimeSpan PushRetry = TimeSpan.FromSeconds(2);

    static bool Died(int code, string output) => (code < 0 || code > 255) && output.Trim().Length == 0;

    static (int Code, string Output) Run(GitClient client, string repo, string[] args)
    {
        var r = client.Run(repo, TimeSpan.FromSeconds(60), args);
        if (r.TimedOut) return (-1, "git took over a minute");
        return (r.Code, r.Output + r.Error);
    }
}