using System.Diagnostics;
using System.Text;

namespace Darg.Core.Planning;

/// <summary>What the Design page writes to a plan is committed at once (WOR-0199; Philip's call, 2026-11-24, reversing his
/// 2026-11-20 one that the page commits nothing), so a plan's state moves with git as it is. Only the plan file goes in
/// the commit, whatever else in its repo is changed or staged; it is pushed as well where the project's rule for the
/// folder (<see cref="Commits"/>) says push. A folder whose rule is never is left uncommitted, and so is a plan outside git.
/// A planner's own turn isn't this: it commits per the repo's rules itself.</summary>
public static class PlanCommits
{
    public enum Outcome { Committed, Pushed, PushFailed, Nothing, NotInGit, Never, Failed }

    public sealed record Result(Outcome Outcome, string Detail = "")
    {
        /// <summary>A sentence for the page's status line, or "" when there was nothing to commit.</summary>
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

    /// <summary>Commit in the background, one after another in the order asked (two edits in a row commit in order).</summary>
    public static Task<Result> Queue(string file, string what, CommitRule? rule, IGit? git = null)
    {
        lock (Gate)
        {
            var next = _tail.ContinueWith(_ => Commit(file, what, rule, git), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _tail = next;
            return next;
        }
    }

    /// <summary>Stage and commit just <paramref name="file"/>, as "Design: name.md: what", then push under the push rule.
    /// No rule commits without pushing; ask commits without pushing too (the person pressing on the page is the yes for
    /// the commit, not for a push).</summary>
    public static Result Commit(string file, string what, CommitRule? rule, IGit? git = null)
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
        // --only with the path: this file's changes and nothing else, though other files stay staged as they were
        (code, output) = Git(client, repo, "commit", "-q", "--only", "-m", $"Design: {Path.GetFileName(file)}: {what}", "--", rel);
        if (code != 0) return new(Outcome.Failed, Last(output));
        if (rule != CommitRule.Push) return new(Outcome.Committed);
        (code, output) = Git(client, repo, "push", "-q");
        // once more a moment later (WOR-0368): on a machine short of memory git's own helpers can fail partway (a local push's
        // unpack-objects did), and pushing the same commit again is harmless; a refusal just says so twice
        if (code != 0) { Thread.Sleep(PushRetry); (code, output) = Git(client, repo, "push", "-q"); }
        return code == 0 ? new(Outcome.Pushed) : new(Outcome.PushFailed, Last(output));
    }

    /// <summary>The repo holding the file: the nearest folder above it with a .git (a folder, or a worktree's file).</summary>
    public static string? RepoOf(string file)
    {
        if (string.IsNullOrEmpty(file) || !Path.IsPathRooted(file)) return null;
        for (var d = Path.GetDirectoryName(Path.GetFullPath(file)); d is not null; d = Path.GetDirectoryName(d))
            if (Repo.IsGit(d)) return d;
        return null;
    }

    static string Last(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "git failed";

    /// <summary>git with its output and errors together; another git at work in the repo (its index.lock) is waited out, and
    /// a git that died before it ran is run once more (WOR-0368, as the sync round's steps are since WOR-0338).</summary>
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

    /// <summary>An exit code outside git's own (0 to 255) with nothing said: Windows couldn't start or keep it (0xC0000142 on a
    /// machine short of memory), so git never ran and running it again is safe.</summary>
    /// <summary>How long after a failed push it is tried again.</summary>
    internal static readonly TimeSpan PushRetry = TimeSpan.FromSeconds(2);

    static bool Died(int code, string output) => (code < 0 || code > 255) && output.Trim().Length == 0;

    static (int Code, string Output) Run(GitClient client, string repo, string[] args)
    {
        var r = client.Run(repo, TimeSpan.FromSeconds(60), args);
        if (r.TimedOut) return (-1, "git took over a minute");
        return (r.Code, r.Output + r.Error);
    }
}