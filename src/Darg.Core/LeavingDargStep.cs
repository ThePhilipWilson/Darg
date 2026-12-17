using System.Diagnostics;
using System.Text;

namespace Darg.Core.Git;

public sealed record LeavingDargPushed(bool Done, string Note, LeavingDarg After, string Branch = "", string? To = null, int Commits = 0,
    LeavingCheck.PushOutcome? Outcome = null, GitReply? Reply = null);

public static class LeavingDargStep
{
    public const string Branch = "darg";

    const string DargRemoteName = "darg";

    public static LeavingDarg Read(string folder)
    {
        if (!DiskProjectData.IsSynced(folder)) return new LeavingDarg(folder, Synced: false);
        using var held = SyncLock.Take(folder, ReadLockWait);
        return ReadHeld(folder);
    }

    public static readonly TimeSpan ReadLockWait = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan PushLockWait = TimeSpan.FromSeconds(60);

    static LeavingDarg ReadHeld(string folder)
    {
        if (!DiskProjectData.IsSynced(folder)) return new LeavingDarg(folder, Synced: false);
        var status = Repo.Status(folder, GitRunner.Default.Git);
        var branch = BranchOf(status);
        return new LeavingDarg(folder, Synced: true, status.Changed.Count, Repo.Unpushed(folder, branch, GitRunner.Default.Git) ?? 0, RemoteFor(folder, branch) is not null);
    }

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

    public static LeavingDargPushed Push(string folder, IHubCli hub, string? account = null, TimeSpan? wait = null, Func<string, (bool Done, string Note)>? pushNow = null)
    {
        if (!DiskProjectData.IsSynced(folder)) return new(false, ".darg isn't synced yet, so there is no branch to push.", Read(folder));
        if (pushNow is not null)
        {
            var (done, note) = pushNow(folder);
            return new(done, note, Read(folder));
        }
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

    public static string Message(int changes) => $"Darg: {changes} {(changes == 1 ? "change" : "changes")} to .darg, committed before leaving this machine";

    static string BranchOf(RepoStatus status) => status.Detached || status.Branch.Length == 0 ? Branch : status.Branch;

    static string FirstLine(string said) =>
        said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(l => !l.StartsWith("hint:", StringComparison.Ordinal)) ?? "git gave no reason";

    static (int Code, string Output) Git(string folder, params string[] args)
    {
        var r = GitRunner.Default.Run(folder, TimeSpan.FromSeconds(30), args);
        if (r.TimedOut) return (-1, "git took too long");
        if (r.Code == -1) return (-1, r.Error);
        return (r.Code, r.Code == 0 ? r.Output : r.Error + r.Output);
    }
}
