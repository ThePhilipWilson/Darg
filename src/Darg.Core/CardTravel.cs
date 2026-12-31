using System.Diagnostics;
using System.Text;

namespace Darg.Core.Agents;

public enum RepoVisibility { Unknown, Private, Public, Missing }

public sealed record CardBranchAt(string Repo, string Branch, string? Account, IHubCli Hub, CommitRule? Rule = null, RepoVisibility? Visibility = null)
{
    public IGit Git { get; init; } = GitRunner.Default.Git;
}

public static class CardTravel
{
    public const string DargRemote = Darg.Core.Sync.DargRemote.Name;

    public sealed record Result(bool Done, string Note, bool Settled = false)
    {
        public static readonly Result Nothing = new(false, "", true);
    }

    public static (string? Remote, string Why) RemoteFor(string repo, RepoVisibility visibility, CommitRule? rule = null) =>
        RemoteFor(repo, visibility, rule, GitRunner.Default.Git);

    public static (string? Remote, string Why) RemoteFor(string repo, RepoVisibility visibility, CommitRule? rule, IGit git)
    {
        var remotes = Git(Client(git), repo, TimeSpan.FromSeconds(30), "remote").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (remotes.Length == 0) return (null, "");
        if (rule is CommitRule.Commit or CommitRule.Ask or CommitRule.Never)
            return (null, $"the project's commit rule for this repo is {Commits.Name(rule.Value)}, so nothing is pushed");
        return visibility switch
        {
            RepoVisibility.Private when remotes.Contains("origin") => ("origin", ""),
            RepoVisibility.Private => (null, "the repo has no origin"),
            RepoVisibility.Public when remotes.Contains(DargRemote) => (DargRemote, ""),
            RepoVisibility.Public => (null, $"the repo is public and has no private `{DargRemote}` remote (its <repo>-darg repo) yet, and work in progress never goes to the public one"),
            _ => (null, "Darg couldn't tell whether the repo's origin is private, so nothing is pushed"),
        };
    }

    public static RepoVisibility VisibilityOf(string repo, string? account, IHubCli hub) =>
        VisibilityOf(repo, account, hub, GitRunner.Default.Git);

    public static RepoVisibility VisibilityOf(string repo, string? account, IHubCli hub, IGit git)
    {
        if (GitHub.ParseRemote(Git(Client(git), repo, TimeSpan.FromSeconds(30), "config", "--get", "remote.origin.url").Output) is not { } gh) return RepoVisibility.Unknown;
        var seen = GitHub.Visibility(gh.Owner, gh.Name, account, hub);
        return seen == RepoVisibility.Missing ? RepoVisibility.Unknown : seen;
    }

    public static Result Push(string repo, string branch, string? account, IHubCli hub, RepoVisibility? visibility = null, CommitRule? rule = null) =>
        Push(repo, branch, account, hub, visibility, rule, GitRunner.Default.Git);

    public static Result Push(string repo, string branch, string? account, IHubCli hub, RepoVisibility? visibility, CommitRule? rule, IGit git)
    {
        if (!Repo.IsGit(repo) || !HasBranch(repo, branch, git)) return Result.Nothing;
        var (code, count) = Git(Client(git), repo, TimeSpan.FromSeconds(30), "rev-list", "--count", $"refs/heads/{branch}", "--not", "--remotes");
        if (code != 0 || !int.TryParse(count.Trim(), out var ahead)) return new(false, "");
        if (ahead == 0) return Result.Nothing;
        var (remote, why) = RemoteFor(repo, visibility ?? VisibilityOf(repo, account, hub, git), rule, git);
        if (remote is null)
            return why.Length == 0 ? Result.Nothing
                : new(false, $"{branch} has {CommitCount(ahead)} only this machine has: {why}. Carrying it on elsewhere won't find them.",
                    Settled: rule is CommitRule.Commit or CommitRule.Ask or CommitRule.Never);
        var push = GitAs(git, repo, remote, account, hub, "push", "--porcelain", remote, $"refs/heads/{branch}:refs/heads/{branch}");
        return push.Code == 0
            ? new(true, $"Pushed {branch} ({CommitCount(ahead)}) to {remote}, so carrying it on on another machine finds its work.", true)
            : new(false, $"Couldn't push {branch} to {remote}: {FirstLine(push.Output)}");
    }

    public static string? Uncommitted(string repo, string branch) => Uncommitted(repo, branch, GitRunner.Default.Git);

    public static string? Uncommitted(string repo, string branch, IGit git)
    {
        var tree = Path.Combine(repo, CardBranch.Worktree(branch));
        if (!Repo.IsGit(tree)) return null;
        var changed = Repo.Status(tree, git).Changed.Count;
        return changed == 0 ? null
            : $"{changed} uncommitted {(changed == 1 ? "change" : "changes")} in {CardBranch.Worktree(branch)} {(changed == 1 ? "stays" : "stay")} on this machine: only commits travel.";
    }

    public static Result Bring(string repo, string branch, string? account, IHubCli hub, IFileStore files, RepoVisibility? visibility = null)
    {
        if (!Repo.IsGit(repo)) return Result.Nothing;
        var dir = CardBranch.Worktree(branch);
        if (Repo.IsGit(Path.Combine(repo, dir)) || CheckedOut(repo, branch)) return Result.Nothing;
        var local = HasBranch(repo, branch, GitRunner.Default.Git);
        var (remote, _) = RemoteFor(repo, visibility ?? VisibilityOf(repo, account, hub));
        string? pushed = null;
        if (remote is not null)
        {
            var tracking = $"refs/remotes/{remote}/{branch}";
            var fetch = GitAs(repo, remote, account, hub, "fetch", "--no-tags", remote, $"+refs/heads/{branch}:{tracking}");
            if (fetch.Code == 0) pushed = tracking;
            else if (!local) return Missing(fetch.Output) ? Result.Nothing : new(false, $"Couldn't fetch {branch} from {remote}: {FirstLine(fetch.Output)}");
        }
        if (!local && pushed is null) return Result.Nothing;
        if (!local)
        {
            if (Git(repo, "merge-base", "--is-ancestor", pushed!, "HEAD").Code == 0) return Result.Nothing;
            var made = Git(repo, "branch", "--no-track", branch, pushed!);
            if (made.Code != 0) return new(false, $"Couldn't make {branch} from {remote}: {FirstLine(made.Output)}");
        }
        else if (pushed is not null && Git(repo, "rev-parse", $"refs/heads/{branch}").Output.Trim() != Git(repo, "rev-parse", pushed).Output.Trim()
                 && Git(repo, "merge-base", "--is-ancestor", $"refs/heads/{branch}", pushed).Code == 0)
            Git(repo, "update-ref", $"refs/heads/{branch}", pushed);
        ExcludeWorktrees(repo, files);
        KeepWorktreesOffTheCheckoutsEditorConfig(repo, files);
        var add = Git(repo, "worktree", "add", dir, branch);
        if (add.Code != 0) return new(false, $"Couldn't check {branch} out in {dir}: {FirstLine(add.Output)}");
        return new(true, remote is not null && pushed is not null
            ? $"Checked {branch} out from {remote} in {dir}, where its work was."
            : $"Checked {branch} out in {dir}, where its work was.");
    }

    public static List<string> AfterTurn(CardBranchAt at) => AfterTurn(at, null, out _);

    public static List<string> AfterTurn(CardBranchAt at, string? before, out string? seen)
    {
        var look = Look(at);
        if (look is not null && look == before) { seen = before; return []; }
        var lines = new List<string>();
        if (Uncommitted(at.Repo, at.Branch, at.Git) is { } left) lines.Add(left);
        var pushed = Push(at.Repo, at.Branch, at.Account, at.Hub, at.Visibility, at.Rule, at.Git);
        if (pushed.Note is { Length: > 0 } said) lines.Add(said);
        seen = pushed.Settled ? look : null;
        return lines;
    }

    public static string? Look(CardBranchAt at)
    {
        if (!Repo.IsGit(at.Repo)) return "no repo";
        var tree = Path.Combine(at.Repo, CardBranch.Worktree(at.Branch));
        var inTree = "";
        if (Repo.IsGit(tree))
        {
            var status = Git(Client(at.Git), tree, TimeSpan.FromSeconds(30), "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all");
            if (status.Code != 0) return null;
            if (status.Output.Split('\0').Contains($"# branch.head {at.Branch}")) return "tree\0" + status.Output;
            inTree = status.Output;
        }
        var head = Git(Client(at.Git), at.Repo, TimeSpan.FromSeconds(30), "rev-parse", "--verify", "--quiet", $"refs/heads/{at.Branch}");
        return head.Code is 0 or 1 ? "ref\0" + head.Output.Trim() + "\0" + inTree : null;
    }

    public static Result Bring(CardBranchAt at, IFileStore files) => Bring(at.Repo, at.Branch, at.Account, at.Hub, files, at.Visibility);

    static bool HasBranch(string repo, string branch, IGit git) => Git(Client(git), repo, TimeSpan.FromSeconds(30), "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}").Code == 0;

    static GitClient Client(IGit git) => GitRunner.Default.With(git);

    static bool CheckedOut(string repo, string branch) =>
        Git(repo, "worktree", "list", "--porcelain").Output.Split('\n').Any(l => l.Trim() == $"branch refs/heads/{branch}");

    static bool Missing(string said) => said.Contains("couldn't find remote ref", StringComparison.OrdinalIgnoreCase);

    static void ExcludeWorktrees(string repo, IFileStore files)
    {
        var common = Git(repo, "rev-parse", "--git-common-dir").Output.Trim();
        if (common.Length == 0) return;
        var file = Path.Combine(Path.IsPathRooted(common) ? common : Path.Combine(repo, common), "info", "exclude");
        try
        {
            var text = files.Exists(file) ? files.ReadAllText(file) : "";
            if (text.Split('\n').Any(l => l.Trim() is ".claude/worktrees/" or ".claude/worktrees" or "/.claude/worktrees/")) return;
            files.AppendAllText(file, (text.Length > 0 && !text.EndsWith('\n') ? "\n" : "") + ".claude/worktrees/\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void KeepWorktreesOffTheCheckoutsEditorConfig(string repo, IFileStore files)
    {
        var file = Path.Combine(repo, ".claude", "worktrees", ".editorconfig");
        try
        {
            if (files.Exists(file)) return;
            files.CreateDirectory(Path.GetDirectoryName(file)!);
            files.WriteAllText(file, "# Worktrees below this folder read their own .editorconfig, never the main checkout's (WOR-0594).\nroot = true\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string CommitCount(int n) => n == 1 ? "1 commit" : $"{n} commits";

    internal static string FirstLine(string said) =>
        said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(l => !l.StartsWith("hint:", StringComparison.Ordinal)) ?? "git gave no reason";

    internal static (int Code, string Output) GitAs(string repo, string remote, string? account, IHubCli hub, params string[] args) =>
        GitAs(GitRunner.Default.Git, repo, remote, account, hub, args);

    internal static (int Code, string Output) GitAs(IGit git, string repo, string remote, string? account, IHubCli hub, params string[] args)
    {
        var r = Repo.Talk(git, repo, remote, account, TimeSpan.FromMinutes(2), hub, args);
        return (r.Code, r.Code == 0 ? r.Output : r.Error + r.Output);
    }

    internal static (int Code, string Output) Git(string repo, params string[] args) => Git(repo, null, TimeSpan.FromSeconds(30), args);

    internal static (int Code, string Output) Git(string repo, TimeSpan wait, params string[] args) => Git(repo, null, wait, args);

    static (int Code, string Output) Git(string repo, IReadOnlyDictionary<string, string>? env, TimeSpan wait, params string[] args) =>
        Git(GitRunner.Default, repo, env, wait, args);

    internal static (int Code, string Output) Git(GitClient client, string repo, TimeSpan wait, params string[] args) => Git(client, repo, null, wait, args);

    static (int Code, string Output) Git(GitClient client, string repo, IReadOnlyDictionary<string, string>? env, TimeSpan wait, string[] args)
    {
        var r = client.RunWith(repo, wait, env, null, args);
        if (r.TimedOut) return (-1, "git took too long");
        if (r.Code == -1 && r.Output.Length == 0 && r.Error.Length > 0 && !r.Ok) return (-1, "git isn't installed or isn't on PATH");
        return (r.Code, r.Code == 0 ? r.Output : r.Error + r.Output);
    }
}
