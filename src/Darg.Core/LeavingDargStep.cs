using System.Diagnostics;
using System.Text;

namespace Darg.Core.Git;

/// <summary>What the leaving check's <c>.darg</c> push did: whether the branch reached its remote, a sentence for the status
/// line (why nothing was pushed, or how the push went), and <c>.darg</c> read again afterwards, so the findings that are left
/// come from <see cref="After"/>. For a push that ran: the branch, where it went (<c>origin/darg</c>), how many commits, and
/// how it went (<see cref="Outcome"/>, with git's <see cref="Reply"/>), so a failure becomes the check's own finding.</summary>
public sealed record LeavingDargPushed(bool Done, string Note, LeavingDarg After, string Branch = "", string? To = null, int Commits = 0,
    LeavingCheck.PushOutcome? Outcome = null, GitReply? Reply = null);

/// <summary>The leaving check's <c>.darg</c> line (LEA-0003): reads the project's <c>.darg</c> with plain git on its worktree
/// (changes not committed, commits on its branch no remote has) and pushes it. Until auto-sync lands, which owns committing
/// and pushing the <c>darg</c> branch, <see cref="Push"/> does it itself; once it does, the caller hands its push-now in and
/// this only reports. A plain <c>.darg</c> folder (not yet on its branch) is "not synced yet": no git runs in it, because
/// git there would read the code repo around it. Every call runs git, so off the UI thread.</summary>
public static class LeavingDargStep
{
    /// <summary>The branch <c>.darg</c> is kept on, used when its worktree's HEAD names none.</summary>
    public const string Branch = "darg";

    /// <summary>The remote a public repo's private <c>-darg</c> repo is added as (the .darg-on-its-own-branch plan).</summary>
    const string DargRemoteName = "darg";

    /// <summary><c>.darg</c> as the check needs it. A folder that isn't the worktree (plain, or missing) reads as not synced,
    /// with nothing else known.</summary>
    public static LeavingDarg Read(string folder)
    {
        if (!DiskProjectData.IsSynced(folder)) return new LeavingDarg(folder, Synced: false);
        // taking the sync lock (briefly) so a round half way through (staged, not yet committed) isn't read as a change
        using var held = SyncLock.Take(folder, ReadLockWait);
        return ReadHeld(folder);
    }

    /// <summary>How long a read waits for an auto-sync round to let <c>.darg</c> go; after that it reads anyway.</summary>
    public static readonly TimeSpan ReadLockWait = TimeSpan.FromSeconds(10);

    /// <summary>How long the push waits for an auto-sync round to let <c>.darg</c> go before saying it couldn't.</summary>
    public static readonly TimeSpan PushLockWait = TimeSpan.FromSeconds(60);

    static LeavingDarg ReadHeld(string folder)
    {
        if (!DiskProjectData.IsSynced(folder)) return new LeavingDarg(folder, Synced: false);
        var status = Repo.Status(folder, GitRunner.Default.Git);
        var branch = BranchOf(status);
        return new LeavingDarg(folder, Synced: true, status.Changed.Count, Repo.Unpushed(folder, branch, GitRunner.Default.Git) ?? 0, RemoteFor(folder, branch) is not null);
    }

    /// <summary>The remote the <c>.darg</c> branch goes to, and the ref there: its upstream if it has one, else a remote
    /// that already holds a branch of its name (<c>darg</c> first, then <c>origin</c>, as the .darg-on-its-own-branch plan
    /// pushes it without setting an upstream). Null when it has never gone anywhere: the check never picks a remote for it,
    /// since a public repo's origin must never get it.</summary>
    public static (string Remote, string Ref)? RemoteFor(string folder, string? branch = null)
    {
        if (!DiskProjectData.IsSynced(folder)) return null;
        branch ??= BranchOf(Repo.Status(folder, GitRunner.Default.Git));
        if (Repo.UpstreamOf(folder, branch) is { } up) return up;
        foreach (var r in Repo.Remotes(folder).OrderBy(r => r == DargRemoteName ? 0 : r == "origin" ? 1 : 2))
            if (Git(folder, "rev-parse", "--verify", "--quiet", $"refs/remotes/{r}/{branch}").Code == 0)
                return (r, $"refs/heads/{branch}");
        return null;
    }

    /// <summary>Gets <c>.darg</c> to its remote: with <paramref name="pushNow"/> (auto-sync's push-now, once it exists) that
    /// does the committing and pushing and this only reads the result; else, when the branch has a remote, it commits every
    /// change with <see cref="Message"/> and pushes the branch there, never forced, signed in as <paramref name="account"/>,
    /// ended after <paramref name="wait"/> (<see cref="LeavingCheck.PushWait"/>). Nothing happens for a plain folder or a
    /// branch with no remote. A failed or slow push is an <see cref="LeavingDargPushed.Outcome"/>, never an exception. It holds
    /// the sync lock (<see cref="SyncLock"/>) while it commits, pushes and reads again, as an auto-sync round does.</summary>
    public static LeavingDargPushed Push(string folder, IHubCli hub, string? account = null, TimeSpan? wait = null, Func<string, (bool Done, string Note)>? pushNow = null)
    {
        if (!DiskProjectData.IsSynced(folder)) return new(false, ".darg isn't synced yet, so there is no branch to push.", Read(folder));
        if (pushNow is not null)
        {
            var (done, note) = pushNow(folder);
            return new(done, note, Read(folder));
        }
        // auto-sync commits and pushes this worktree too (AUT-0004): its rounds and this take turns through the sync lock,
        // or one's commit moves HEAD under the other's and a change staged by one reads as not committed to the other
        using var held = SyncLock.Take(folder, PushLockWait);
        if (held is null)
            return new(false, ".darg is still being synced by another round of Darg's, so the check didn't push it; check again in a moment.", Read(folder));
        return PushHeld(folder, hub, account, wait);
    }

    static LeavingDargPushed PushHeld(string folder, IHubCli hub, string? account, TimeSpan? wait)
    {
        var before = ReadHeld(folder);
        var branch = BranchOf(Repo.Status(folder, GitRunner.Default.Git));
        if (RemoteFor(folder, branch) is not { } target)
            return new(false, ".darg's branch has never been pushed anywhere, so Darg won't pick a remote for it.", before, branch);
        var to = $"{target.Remote}/{target.Ref["refs/heads/".Length..]}";
        if (before.Changed == 0 && before.Unpushed == 0) return new(true, "", before, branch, to);

        if (before.Changed > 0)
        {
            var add = Git(folder, "add", "-A");
            var commit = add.Code == 0 ? Git(folder, "commit", "-q", "-m", Message(before.Changed)) : add;
            if (commit.Code != 0) return new(false, $"Couldn't commit .darg: {FirstLine(commit.Output)}", ReadHeld(folder), branch, to);
        }
        var commits = Repo.Unpushed(folder, branch, GitRunner.Default.Git) ?? before.Unpushed;
        var reply = Repo.Push(folder, target.Remote, branch, target.Ref, account, wait ?? LeavingCheck.PushWait, hub);
        var outcome = LeavingCheck.Outcome(reply);
        var after = ReadHeld(folder);
        return outcome == LeavingCheck.PushOutcome.Pushed
            ? new(true, $"Pushed .darg to {to}.", after, branch, to, commits, outcome, reply)
            : new(false, $"Couldn't push .darg to {to}: {FirstLine(reply.Error + "\n" + reply.Output)}", after, branch, to, commits, outcome, reply);
    }

    /// <summary>The commit message for <paramref name="changes"/> files: counts only, never a file name or a title, so no name
    /// from the never-commit list can reach a commit (a card's title is in its file name).</summary>
    public static string Message(int changes) => $"Darg: {changes} {(changes == 1 ? "change" : "changes")} to .darg, committed before leaving this machine";

    static string BranchOf(RepoStatus status) => status.Detached || status.Branch.Length == 0 ? Branch : status.Branch;

    static string FirstLine(string said) =>
        said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(l => !l.StartsWith("hint:", StringComparison.Ordinal)) ?? "git gave no reason";

    /// <summary>A local git call in <paramref name="folder"/> (add, commit, a ref lookup): its output, or on failure what it
    /// said on stderr then stdout; -1 when it took over 30 seconds or there is no git.</summary>
    static (int Code, string Output) Git(string folder, params string[] args)
    {
        var r = GitRunner.Default.Run(folder, TimeSpan.FromSeconds(30), args);
        if (r.TimedOut) return (-1, "git took too long");
        if (r.Code == -1) return (-1, r.Error);
        return (r.Code, r.Code == 0 ? r.Output : r.Error + r.Output);
    }
}
