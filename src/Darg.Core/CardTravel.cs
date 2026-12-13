using System.Diagnostics;
using System.Text;

namespace Darg.Core.Agents;

/// <summary>Whether a repo is private, as GitHub says (<see cref="GitHub.Visibility"/>). Missing: no such repo the account
/// can see (a private one it can't see answers the same).</summary>
public enum RepoVisibility { Unknown, Private, Public, Missing }

/// <summary>A card agent's branch, where it is: the repo it works in (its main checkout), the branch
/// (<see cref="CardBranch.Of"/>), the project's gh account and its commit rule for the repo. <see cref="Visibility"/> is for
/// the tests; null reads it through gh.</summary>
public sealed record CardBranchAt(string Repo, string Branch, string? Account, CommitRule? Rule = null, RepoVisibility? Visibility = null);

/// <summary>A card agent's branch travels with it (AGE-0008): when its turn ends with commits on its card branch that no
/// remote has, the branch is pushed (<see cref="Push"/>), and carrying the agent on where the branch or its worktree isn't
/// fetches it and adds the worktree at the same repo-relative path, <see cref="CardBranch.Worktree"/>, before resuming
/// (<see cref="Bring"/>). Where it goes (the plan's second Question): a private repo's own origin; a public repo's private
/// <c>&lt;repo&gt;-darg</c> repo, as the remote named <see cref="DargRemote"/>, never the public one; a repo whose visibility
/// can't be read, nowhere. A push runs the repo's own hooks (its pre-push never-commit check), never past them. Only
/// commits travel: <see cref="Uncommitted"/> says what a worktree holds that won't. Every call runs git, so off the UI thread.</summary>
public static class CardTravel
{
    /// <summary>The remote a public repo's private <c>&lt;repo&gt;-darg</c> repo is added as (the .darg-on-its-own-branch plan).</summary>
    public const string DargRemote = Darg.Core.Sync.DargRemote.Name;

    /// <summary>What happened, as the transcript says it; an empty <see cref="Note"/> is nothing worth a line (no branch,
    /// nothing new, no remote at all).</summary>
    /// <param name="Settled">From <see cref="Push"/>: nothing is left to try for the branch as it stands (pushed, nothing
    /// new, no remote, or a commit rule that keeps it here), so until it moves another look would find the same
    /// (<see cref="AfterTurn(CardBranchAt, string?, out string?)"/>). A push that failed, or a visibility gh couldn't read, isn't.</param>
    public sealed record Result(bool Done, string Note, bool Settled = false)
    {
        public static readonly Result Nothing = new(false, "", true);
    }

    /// <summary>The remote card branches of <paramref name="repo"/> go to, or null with why not ("" when there is no remote
    /// at all, which needs no saying).</summary>
    /// <param name="rule">The project's commit rule for the repo: commit only, ask or never keep the branch here.</param>
    public static (string? Remote, string Why) RemoteFor(string repo, RepoVisibility visibility, CommitRule? rule = null)
    {
        var remotes = Git(repo, "remote").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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

    /// <summary>Whether <paramref name="repo"/>'s origin is private, read through gh as the project's account
    /// (<see cref="GitHub.Visibility"/>, kept 10 minutes). Not on GitHub, or gh can't say: Unknown.</summary>
    public static RepoVisibility VisibilityOf(string repo, string? account)
    {
        // origin's URL as configured, not as insteadOf rewrites it: that names the GitHub repo
        if (GitHub.ParseRemote(Git(repo, "config", "--get", "remote.origin.url").Output) is not { } gh) return RepoVisibility.Unknown;
        var seen = GitHub.Visibility(gh.Owner, gh.Name, account);
        return seen == RepoVisibility.Missing ? RepoVisibility.Unknown : seen;
    }

    /// <summary>After a turn: push <paramref name="branch"/> when it has commits no remote has.</summary>
    /// <param name="visibility">Known already (the tests); null: read through gh, once there is something to push.</param>
    public static Result Push(string repo, string branch, string? account, RepoVisibility? visibility = null, CommitRule? rule = null)
    {
        if (!Repo.IsGit(repo) || !HasBranch(repo, branch)) return Result.Nothing;
        var (code, count) = Git(repo, "rev-list", "--count", $"refs/heads/{branch}", "--not", "--remotes");
        if (code != 0 || !int.TryParse(count.Trim(), out var ahead)) return new(false, "");
        if (ahead == 0) return Result.Nothing;
        var (remote, why) = RemoteFor(repo, visibility ?? VisibilityOf(repo, account), rule);
        if (remote is null)
            return why.Length == 0 ? Result.Nothing
                : new(false, $"{branch} has {CommitCount(ahead)} only this machine has: {why}. Carrying it on elsewhere won't find them.",
                    Settled: rule is CommitRule.Commit or CommitRule.Ask or CommitRule.Never);
        var push = GitAs(repo, remote, account, "push", "--porcelain", remote, $"refs/heads/{branch}:refs/heads/{branch}");
        return push.Code == 0
            ? new(true, $"Pushed {branch} ({CommitCount(ahead)}) to {remote}, so carrying it on on another machine finds its work.", true)
            : new(false, $"Couldn't push {branch} to {remote}: {FirstLine(push.Output)}");
    }

    /// <summary>What a card branch's worktree holds that won't travel: a line saying how many uncommitted changes, or null
    /// when it has none (or isn't there).</summary>
    public static string? Uncommitted(string repo, string branch)
    {
        var tree = Path.Combine(repo, CardBranch.Worktree(branch));
        if (!Repo.IsGit(tree)) return null;
        var changed = Repo.Status(tree).Changed.Count;
        return changed == 0 ? null
            : $"{changed} uncommitted {(changed == 1 ? "change" : "changes")} in {CardBranch.Worktree(branch)} {(changed == 1 ? "stays" : "stay")} on this machine: only commits travel.";
    }

    /// <summary>Before carrying a card agent on: when its branch isn't checked out here, fetch it and add its worktree at
    /// <see cref="CardBranch.Worktree"/>, so the agent finds its work at the path its history names. A local branch behind
    /// the pushed one is moved up to it; one ahead or apart is left as it is. A pushed branch already merged into the
    /// repo's HEAD is the end of the work, not more of it, and is left alone.</summary>
    public static Result Bring(string repo, string branch, string? account, RepoVisibility? visibility = null)
    {
        if (!Repo.IsGit(repo)) return Result.Nothing;
        var dir = CardBranch.Worktree(branch);
        if (Repo.IsGit(Path.Combine(repo, dir)) || CheckedOut(repo, branch)) return Result.Nothing;
        var local = HasBranch(repo, branch);
        var (remote, _) = RemoteFor(repo, visibility ?? VisibilityOf(repo, account)); // a fetch only reads: no commit rule keeps it
        string? pushed = null;
        if (remote is not null)
        {
            var tracking = $"refs/remotes/{remote}/{branch}";
            var fetch = GitAs(repo, remote, account, "fetch", "--no-tags", remote, $"+refs/heads/{branch}:{tracking}");
            if (fetch.Code == 0) pushed = tracking;
            else if (!local) return Missing(fetch.Output) ? Result.Nothing : new(false, $"Couldn't fetch {branch} from {remote}: {FirstLine(fetch.Output)}");
        }
        if (!local && pushed is null) return Result.Nothing;
        if (!local)
        {
            if (Git(repo, "merge-base", "--is-ancestor", pushed!, "HEAD").Code == 0) return Result.Nothing; // merged: done with
            var made = Git(repo, "branch", "--no-track", branch, pushed!);
            if (made.Code != 0) return new(false, $"Couldn't make {branch} from {remote}: {FirstLine(made.Output)}");
        }
        else if (pushed is not null && Git(repo, "rev-parse", $"refs/heads/{branch}").Output.Trim() != Git(repo, "rev-parse", pushed).Output.Trim()
                 && Git(repo, "merge-base", "--is-ancestor", $"refs/heads/{branch}", pushed).Code == 0)
            Git(repo, "update-ref", $"refs/heads/{branch}", pushed); // the other machine went further
        ExcludeWorktrees(repo);
        var add = Git(repo, "worktree", "add", dir, branch);
        if (add.Code != 0) return new(false, $"Couldn't check {branch} out in {dir}: {FirstLine(add.Output)}");
        return new(true, remote is not null && pushed is not null
            ? $"Checked {branch} out from {remote} in {dir}, where its work was."
            : $"Checked {branch} out in {dir}, where its work was.");
    }

    /// <summary>After a card agent's turn: push its branch (<see cref="Push"/>) and say what its worktree holds that won't
    /// travel (<see cref="Uncommitted"/>). The lines worth putting in its transcript, in order.</summary>
    public static List<string> AfterTurn(CardBranchAt at) => AfterTurn(at, null, out _);

    /// <summary><see cref="AfterTurn(CardBranchAt)"/>, skipped when the branch hasn't moved since the last turn (WOR-0325):
    /// <paramref name="before"/> is the <paramref name="seen"/> the last call gave back. One git process (<see cref="Look"/>)
    /// tells whether the branch's commit or its worktree's status changed; when neither did and the last call left nothing
    /// to try, nothing more runs and no line is given. <paramref name="seen"/> is null while something is still to try (a
    /// push that failed, a visibility gh couldn't read), so the next turn tries again.</summary>
    public static List<string> AfterTurn(CardBranchAt at, string? before, out string? seen)
    {
        var look = Look(at);
        if (look is not null && look == before) { seen = before; return []; }
        var lines = new List<string>();
        if (Uncommitted(at.Repo, at.Branch) is { } left) lines.Add(left);
        var pushed = Push(at.Repo, at.Branch, at.Account, at.Visibility, at.Rule);
        if (pushed.Note is { Length: > 0 } said) lines.Add(said);
        seen = pushed.Settled ? look : null;
        return lines;
    }

    /// <summary>How a card branch stands, in one git process, to tell whether a turn moved it (WOR-0325): with its worktree
    /// at <see cref="CardBranch.Worktree"/> on the branch, that worktree's <c>git status</c> (its commit and every change);
    /// otherwise the branch's commit (empty when there is no such branch). Null when git couldn't say, which never matches.</summary>
    public static string? Look(CardBranchAt at)
    {
        if (!Repo.IsGit(at.Repo)) return "no repo";
        var tree = Path.Combine(at.Repo, CardBranch.Worktree(at.Branch));
        var inTree = "";
        if (Repo.IsGit(tree))
        {
            var status = Git(tree, "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all");
            if (status.Code != 0) return null;
            if (status.Output.Split('\0').Contains($"# branch.head {at.Branch}")) return "tree\0" + status.Output;
            inTree = status.Output; // on another branch: its changes still count (Uncommitted reads them), and the branch is read apart
        }
        var head = Git(at.Repo, "rev-parse", "--verify", "--quiet", $"refs/heads/{at.Branch}");
        return head.Code is 0 or 1 ? "ref\0" + head.Output.Trim() + "\0" + inTree : null;
    }

    /// <summary><see cref="Bring"/> for a card agent's branch.</summary>
    public static Result Bring(CardBranchAt at) => Bring(at.Repo, at.Branch, at.Account, at.Visibility);

    static bool HasBranch(string repo, string branch) => Git(repo, "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}").Code == 0;

    /// <summary>The branch is checked out in some worktree of the repo (its main checkout too): git won't add another.</summary>
    static bool CheckedOut(string repo, string branch) =>
        Git(repo, "worktree", "list", "--porcelain").Output.Split('\n').Any(l => l.Trim() == $"branch refs/heads/{branch}");

    /// <summary>A fetch refused because the remote has no such branch (no work was pushed), as opposed to a network or sign-in failure.</summary>
    static bool Missing(string said) => said.Contains("couldn't find remote ref", StringComparison.OrdinalIgnoreCase);

    /// <summary><c>.claude/worktrees/</c> in the repo's <c>.git/info/exclude</c>, as card agents are told to add it.</summary>
    static void ExcludeWorktrees(string repo)
    {
        var common = Git(repo, "rev-parse", "--git-common-dir").Output.Trim();
        if (common.Length == 0) return;
        var file = Path.Combine(Path.IsPathRooted(common) ? common : Path.Combine(repo, common), "info", "exclude");
        try
        {
            var text = File.Exists(file) ? File.ReadAllText(file) : "";
            if (text.Split('\n').Any(l => l.Trim() is ".claude/worktrees/" or ".claude/worktrees" or "/.claude/worktrees/")) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.AppendAllText(file, (text.Length > 0 && !text.EndsWith('\n') ? "\n" : "") + ".claude/worktrees/\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string CommitCount(int n) => n == 1 ? "1 commit" : $"{n} commits";

    internal static string FirstLine(string said) =>
        said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(l => !l.StartsWith("hint:", StringComparison.Ordinal)) ?? "git gave no reason";

    /// <summary>A git call that talks to <paramref name="remote"/>, signed in as the project's account (<see cref="Repo.Talk"/>).</summary>
    internal static (int Code, string Output) GitAs(string repo, string remote, string? account, params string[] args)
    {
        var r = Repo.Talk(repo, remote, account, TimeSpan.FromMinutes(2), args);
        return (r.Code, r.Code == 0 ? r.Output : r.Error + r.Output);
    }

    internal static (int Code, string Output) Git(string repo, params string[] args) => Git(repo, null, TimeSpan.FromSeconds(30), args);

    /// <summary>git in <paramref name="repo"/>, given <paramref name="wait"/> to finish (a call that deletes a whole checkout).</summary>
    internal static (int Code, string Output) Git(string repo, TimeSpan wait, params string[] args) => Git(repo, null, wait, args);

    /// <summary>git in <paramref name="repo"/>: its output, or on failure what it said on stderr then stdout.</summary>
    static (int Code, string Output) Git(string repo, IReadOnlyDictionary<string, string>? env, TimeSpan wait, params string[] args)
    {
        GitRunner.Note(args);
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.quotepath=off");
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;
        try
        {
            using var p = Process.Start(psi)!;
            var (output, error) = Pipes.ReadBoth(p, "git"); // WOR-0331: on threads of their own, not the pool's
            if (!p.WaitForExit(wait)) { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } return (-1, "git took too long"); }
            return (p.ExitCode, p.ExitCode == 0 ? output.Result : error.Result + output.Result);
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, "git isn't installed or isn't on PATH"); }
    }
}
